using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Policies;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>Enemy spell decisions exercised through the live session update and common casting path.</summary>
public sealed class DaggerfallEnemyMagicSessionTests
{
    [Fact]
    public void Ranged_enemy_spell_uses_the_common_flight_owner_and_delivers_only_on_impact()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long imp = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(imp).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)imp), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 1d,
            PerceptionPairKind.Visible, 1d));

        double healthBefore = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Current;
        fixture.Spatial.FloorHit = _ => default;
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        Assert.True(session.LastEnemySpell.TryGetValue(imp, out DaggerfallEnemySpellEvidence? evidence));
        Assert.NotNull(evidence);
        Assert.Equal("spell.007", evidence.SpellKey);
        Assert.Equal(DaggerfallSpellTarget.SingleTargetAtRange, evidence.Target);
        Assert.Equal(DaggerfallCastOutcome.Released, evidence.Outcome);
        DaggerfallLiveSpell flight = Assert.Single(session.Casting.PendingRangedFlights);
        Assert.False(flight.Delivered);
        Assert.Equal(1d / 60d, flight.DungeonFlightElapsedSeconds, 8);
        Assert.Single(session.SpellFlights.Views());
        Assert.Equal(healthBefore, session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Current);

        fixture.Spatial.FloorHit = request => request.Direction.Z > .99f
            ? new SpatialHit
            {
                Present = true,
                Kind = SpatialHitKind.Entity,
                Entity = session.State.Actors.Player.Actor.Entity.Value,
                Point = request.Origin + request.Direction * (float)request.MaxDistance,
            }
            : default;
        session.Update(new ProductUpdate(OuterUpdate(2), []));

        Assert.True(flight.Delivered);
        Assert.Empty(session.Casting.PendingRangedFlights);
        Assert.Contains(flight.Results, result => result.Outcome is DaggerfallCastOutcome.Applied or DaggerfallCastOutcome.Resisted);
        Assert.NotEqual(DaggerfallCastOutcome.Released, flight.Results[0].Outcome);
        Assert.True(session.State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Current <= healthBefore);
    }

    [Fact]
    public void Ranged_enemy_spell_requires_clear_engine_path_before_readiness_and_cost()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long imp = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        Track magicka = session.State.Actors.Get(imp).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value));
        magicka.SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)imp), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 1d,
            PerceptionPairKind.Visible, 1d));
        fixture.Spatial.OverlapHit = _ => default;
        fixture.Spatial.CapsuleCastHit = _ => new SpatialHit
        {
            Present = true,
            Kind = SpatialHitKind.StaticMesh,
            Point = playerPosition.ToVector() - Vector3.UnitZ * 5f,
        };
        double before = magicka.Current;

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        Assert.Empty(session.Casting.PendingRangedFlights);
        Assert.False(session.LastEnemySpell.TryGetValue(imp, out DaggerfallEnemySpellEvidence? blocked) && blocked.Target is DaggerfallSpellTarget.SingleTargetAtRange or DaggerfallSpellTarget.AreaAtRange);
        Assert.NotEmpty(fixture.Spatial.CapsuleCastRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_caster_pursuing_another_actor_casts_at_it_through_a_lane_only_that_actor_may_stand_in(bool playerInLane)
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long imp = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        long victim = session.SpawnActor("imp", new ActorPose(playerPosition with { X = playerPosition.X + 10f, Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(imp).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        session.EnemyBehavior.Overrides.SetTarget(imp, victim);
        session.EnemyBehavior.Trace.Follow(imp);
        // Everyone sees whomever they look for, ten metres off and straight ahead.
        fixture.Perception.Responder = request => Receipt([.. request.Observers.ToArray().SelectMany(observer => request.Targets.ToArray()
            .Select(target => new PerceptionPair(observer.Entity, target.Entity, 10d, 1d, PerceptionPairKind.Visible, 1d)))]);
        // The lane meets the victim itself, or the player standing in it.
        ulong inLane = playerInLane ? session.State.Actors.Player.Actor.Entity.Value : session.State.Actors.Get(victim).Actor.Entity.Value;
        fixture.Spatial.OverlapHit = _ => default;
        fixture.Spatial.CapsuleCastHit = _ => new SpatialHit { Present = true, Kind = SpatialHitKind.Entity, Entity = inLane };

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        Assert.Equal(victim, session.EnemyBehavior.LastEvidence[imp].Target?.DurableId);
        // Only the player's pair has a senses rule (stealth, language, illusions); the victim is the Engine's sight alone.
        Assert.False(session.EnemyBehavior.LastPerception.ContainsKey(imp));
        // The step's decision, before the delivery the release reported beside it.
        IReadOnlyList<DaggerfallDecisionGate> gates = session.EnemyBehavior.Trace.Recent.Last(record => record.Gates[0].Policy != "delivery").Gates;
        if (playerInLane)
        {
            Assert.Contains(gates, gate => gate is { Policy: DaggerfallScoredEnemyTactic.Policy, Reason: "lane-blocked" } && gate.Gate.StartsWith("spell:", StringComparison.Ordinal));
            Assert.DoesNotContain(session.Casting.PendingRangedFlights, flight => flight.CasterId == imp);
            return;
        }
        DaggerfallDecisionGate cast = Assert.Single(gates, gate => gate is { Policy: "spell", Gate: "cast" });
        Assert.Equal(DaggerfallGateOutcome.Passed, cast.Outcome);
        Assert.Equal(victim, (long)cast.Values.Single(value => value.Name == "intended").Value);
        Assert.Equal(DaggerfallCastOutcome.Released, session.LastEnemySpell[imp].Outcome);
        Assert.Single(session.Casting.PendingRangedFlights, flight => flight.CasterId == imp);
    }

    /// <summary>
    /// A room with a floor at the casters' feet and, between caster and player, perhaps a pillar: the Engine's capsule
    /// queries meet the floor when the capsule dips below it and the pillar when its sweep passes within reach of it.
    /// A lane swept along the floor is never clear; one swept at chest height is, unless the pillar stands in it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_ground_casters_lane_runs_at_chest_height_clear_over_the_floor_and_held_by_a_pillar(bool pillar)
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long caster = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(caster).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)caster), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 1d,
            PerceptionPairKind.Visible, 1d));
        float floor = playerPosition.Y;
        // The pillar stands halfway between where the caster was placed and the player.
        Vector3 placed = session.State.Actors.Get(caster).Position.ToVector();
        Vector2 column = new((placed.X + playerPosition.X) / 2f, (placed.Z + playerPosition.Z) / 2f);
        SpatialHit Room(SpatialCapsuleQueryRequest request)
        {
            Vector3 start = request.Center, end = request.Center + request.Translation;
            float reach = (float)(request.Radius + request.HalfHeight);
            if (MathF.Min(start.Y, end.Y) - reach < floor)
                return new SpatialHit { Present = true, Kind = SpatialHitKind.StaticMesh, Point = start with { Y = floor } };
            Vector2 a = new(start.X, start.Z), b = new(end.X, end.Z), along = b - a;
            float t = along.LengthSquared() > 0f ? Math.Clamp(Vector2.Dot(column - a, along) / along.LengthSquared(), 0f, 1f) : 0f;
            return pillar && Vector2.Distance(a + along * t, column) <= .3f + (float)request.Radius
                ? new SpatialHit { Present = true, Kind = SpatialHitKind.StaticMesh, Point = new(column.X, start.Y, column.Y) }
                : default;
        }
        fixture.Spatial.OverlapHit = Room;
        fixture.Spatial.CapsuleCastHit = Room;
        // The caster stands where it was placed, so its lane runs through the pillar's spot.
        fixture.Spatial.KeepPosition = true;
        fixture.Spatial.FloorHit = _ => default;

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        if (pillar)
        {
            // Behind the pillar the ranged bolt is held: no ranged flight is released.
            Assert.Empty(session.Casting.PendingRangedFlights);
            Assert.False(session.LastEnemySpell.TryGetValue(caster, out DaggerfallEnemySpellEvidence? held) && held.Target is DaggerfallSpellTarget.SingleTargetAtRange or DaggerfallSpellTarget.AreaAtRange);
            return;
        }
        Assert.Equal(DaggerfallCastOutcome.Released, session.LastEnemySpell[caster].Outcome);
        Assert.Single(session.Casting.PendingRangedFlights);
        // The bolt leaves the caster's chest and flies level at the player's.
        DaggerfallDungeonSpellFlightView bolt = Assert.Single(session.SpellFlights.Views());
        Assert.Equal(floor + DaggerfallContactBody.ChestHeight, bolt.Position.Y, 3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Caster_with_a_ready_ranged_spell_holds_the_ranged_band(bool pathClear)
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long imp = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(imp).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)imp), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 1d,
            PerceptionPairKind.Visible, 1d));
        if (!pathClear)
        {
            fixture.Spatial.OverlapHit = _ => default;
            fixture.Spatial.CapsuleCastHit = _ => new SpatialHit
            {
                Present = true,
                Kind = SpatialHitKind.StaticMesh,
                Point = playerPosition.ToVector() - Vector3.UnitZ * 5f,
            };
        }

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // EnemyMotor.DoRangedAttack: a ready ranged spell stands or strafes; a blocked path runs the melee band.
        EnemyBehaviorState state = session.EnemyBehavior.LastEvidence[imp].State;
        if (pathClear) Assert.Contains(state, new[] { EnemyBehaviorState.Idle, EnemyBehaviorState.Strafe });
        else Assert.Equal(EnemyBehaviorState.Chase, state);
    }

    [Fact]
    public void Ordinary_enemy_missile_consumes_all_admitted_catch_up_steps()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long imp = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(imp).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)imp), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 1d,
            PerceptionPairKind.Visible, 1d));
        fixture.Spatial.KeepPosition = true;
        fixture.Spatial.FloorHit = _ => default;

        ProductUpdateFacts facts = OuterUpdate(1) with { SimulationStep = 3, AdmittedStepCount = 3 };
        session.Update(new ProductUpdate(facts, []));

        DaggerfallLiveSpell flight = Assert.Single(session.Casting.PendingRangedFlights);
        Assert.Equal(3d / 60d, flight.DungeonFlightElapsedSeconds, 8);
        DaggerfallDungeonSpellFlightView view = Assert.Single(session.SpellFlights.Views());
        Assert.Contains(fixture.Spatial.CapsuleCastRequests, request => MathF.Abs(Vector3.Distance(request.Center, view.Position.ToVector()) - 1.25f) < 1e-4f);
    }

    [Fact]
    public void A_spell_admitted_out_of_strike_reach_closes_the_action_door_for_the_rest_of_the_catch_up_window()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long imp = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(imp).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)imp), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 1d,
            PerceptionPairKind.Visible, 1d));
        fixture.Spatial.FloorHit = _ => default;
        session.EnemyBehavior.Trace.Follow(imp);

        session.Update(new ProductUpdate(OuterUpdate(1) with { SimulationStep = 3, AdmittedStepCount = 3 }, []));

        Assert.Single(session.Casting.PendingRangedFlights);
        DaggerfallDecisionRecord[] decisions = [.. session.EnemyBehavior.Trace.Recent.Where(record => record.Gates[0].Policy != "delivery")];
        // The cast at step 3 is ten metres off, beyond any strike, so the physical chain refuses it as ineligible.
        DaggerfallDecisionRecord cast = Assert.Single(decisions, record => record.FirstStep == 3);
        DaggerfallDecisionGate physical = Assert.Single(cast.Gates, gate => gate.Policy == "attack" && gate.Gate == "physical");
        Assert.NotEqual("spell-took-action", physical.Reason);
        // Steps 4 and 5 of the same Engine update find the door closed.
        Assert.All(decisions.Where(record => record.FirstStep > 3), record =>
            Assert.Contains(record.Gates, gate => gate is { Policy: DaggerfallScoredEnemyTactic.Policy, Gate: "action", Outcome: DaggerfallGateOutcome.Refused, Reason: "action-taken-this-update" }));
        Assert.Equal(5UL, decisions[^1].LastStep);
    }

    [Fact]
    public void Late_batch_enemy_release_is_aged_only_from_its_admitted_step()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long imp = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(imp).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        PerceptionReadoutResult visible = Receipt(new PerceptionPair(
            checked((ulong)imp), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 1d,
            PerceptionPairKind.Visible, 1d));
        PerceptionReadoutResult occluded = Receipt(new PerceptionPair(
            checked((ulong)imp), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 0d,
            PerceptionPairKind.Occluded, 0d));
        // Count this imp's admitted observations, independently of the site's actor population.
        int impObservations = 0;
        fixture.Perception.Responder = request => request.Observers.Span[0].Entity == (ulong)imp
            && ++impObservations >= 2 ? visible : occluded;
        fixture.Spatial.KeepPosition = true;
        fixture.Spatial.FloorHit = _ => default;

        ProductUpdateFacts facts = OuterUpdate(1) with { SimulationStep = 3, AdmittedStepCount = 3 };
        session.Update(new ProductUpdate(facts, []));

        DaggerfallLiveSpell flight = Assert.Single(session.Casting.PendingRangedFlights);
        // The first inner step is deliberately occluded. The spell enters at step 4 and gets the
        // step-4 and step-5 slices, while the step-3 slice must never be charged retroactively.
        Assert.Equal(4UL, flight.ReleaseSimulationStep);
        Assert.Equal(2d / 60d, flight.DungeonFlightElapsedSeconds, 8);
        DaggerfallDungeonSpellFlightView view = Assert.Single(session.SpellFlights.Views());
        Assert.Contains(fixture.Spatial.CapsuleCastRequests, request => MathF.Abs(Vector3.Distance(request.Center, view.Position.ToVector()) - 25f * (2f / 60f)) < 1e-4f);
        Assert.True(fixture.Perception.Requests.Count >= 3);
    }

    [Fact]
    public void Caster_only_enemy_spell_is_delivered_immediately_and_duplicate_is_suppressed()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long shaman = session.SpawnActor("orc-shaman", new ActorPose(playerPosition with { Z = playerPosition.Z - 3.5f }, 0f), level: 1);
        session.State.Actors.Get(shaman).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)shaman), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 3.5d, 1d,
            PerceptionPairKind.Visible, 1d));

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        Assert.True(session.LastEnemySpell.TryGetValue(shaman, out DaggerfallEnemySpellEvidence? evidence));
        Assert.NotNull(evidence);
        Assert.Equal(DaggerfallSpellTarget.CasterOnly, evidence.Target);
        Assert.Equal(DaggerfallCastOutcome.DeliveryCompleted, evidence.Outcome);
        Assert.Contains(session.State.Effects.Active, effect => effect.TargetId == shaman);
        Assert.Null(session.State.Actors.Get(shaman).Attack.Pending);
        int activeEffects = session.State.Effects.Active.Count;

        session.Update(new ProductUpdate(OuterUpdate(2), []));

        Assert.Equal(activeEffects, session.State.Effects.Active.Count);
        Assert.True(session.LastEnemySpell.TryGetValue(shaman, out DaggerfallEnemySpellEvidence? repeated));
        Assert.Equal(evidence, repeated);
    }

    [Fact]
    public void Caster_only_enemy_spell_owns_the_whole_admitted_catch_up_window()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long shaman = session.SpawnActor("orc-shaman", new ActorPose(playerPosition with { Z = playerPosition.Z - 3.5f }, 0f), level: 1);
        session.State.Actors.Get(shaman).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)shaman), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 3.5d, 1d,
            PerceptionPairKind.Visible, 1d));

        ProductUpdateFacts facts = OuterUpdate(1) with { SimulationStep = 3, AdmittedStepCount = 3 };
        session.Update(new ProductUpdate(facts, []));

        Assert.True(session.LastEnemySpell.TryGetValue(shaman, out DaggerfallEnemySpellEvidence? evidence));
        Assert.NotNull(evidence);
        Assert.Equal(DaggerfallCastOutcome.DeliveryCompleted, evidence.Outcome);
        Assert.Null(session.State.Actors.Get(shaman).Attack.Pending);
    }

    [Fact]
    public void Classic_touch_spell_does_not_use_enhanced_closing_target_allowance()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long ghost = session.SpawnActor("ghost", new ActorPose(playerPosition with { Z = playerPosition.Z - 3.5f }, 0f), level: 1);
        session.State.Actors.Get(ghost).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)ghost), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 3.5d, 1d,
            PerceptionPairKind.Visible, 1d));
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        session.State.Actors.Get(ghost).ApplyPose(new ActorPose(playerPosition with { Z = playerPosition.Z - 2.5f }, 0f));
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)ghost), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 2.5d, 1d,
            PerceptionPairKind.Visible, 1d));
        session.Update(new ProductUpdate(OuterUpdate(2), []));

        Assert.DoesNotContain(ghost, session.LastEnemySpell);
    }

    [Fact]
    public void A_touch_that_meets_no_one_is_one_paid_admitted_cast_with_no_physical_fallback_across_the_catch_up_window()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        // A ghost's only spell is a touch; its volume meets no body because no contact is answered.
        long ghost = session.SpawnActor("ghost", new ActorPose(playerPosition with { Z = playerPosition.Z - 1f }, 0f), level: 1);
        Track magicka = session.State.Actors.Get(ghost).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value));
        magicka.SetCurrent(1000, clamp: true);
        double before = magicka.Current;
        long sequence = session.Casting.NextSequence;
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)ghost), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 1d, 1d,
            PerceptionPairKind.Visible, 1d));

        session.Update(new ProductUpdate(OuterUpdate(1) with { SimulationStep = 3, AdmittedStepCount = 3 }, []));

        Assert.True(session.LastEnemySpell.TryGetValue(ghost, out DaggerfallEnemySpellEvidence? evidence));
        Assert.Equal(("spell.033", DaggerfallCastOutcome.Missed), (evidence!.SpellKey, evidence.Outcome));
        Assert.Equal(sequence + 1, session.Casting.NextSequence);
        Assert.True(magicka.Current < before);
        Assert.Null(session.State.Actors.Get(ghost).Attack.Pending);
        Assert.NotEmpty(fixture.Spatial.OverlapContactsRequests);
    }

    [Fact]
    public void Human_class_caster_uses_its_level_tier_through_the_same_enemy_decision()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        int mobileId = definitions.EnemySpells.ClassCasters.Order().First();
        DaggerfallMobileDefinition mobile = definitions.Mobiles.Mobiles[mobileId];
        string actorKey = DaggerfallEncounterActors.ActorFor(mobile).Value;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long caster = session.SpawnActor(actorKey, new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(caster).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)caster), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 1d,
            PerceptionPairKind.Visible, 1d));

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        Assert.True(session.LastEnemySpell.TryGetValue(caster, out DaggerfallEnemySpellEvidence? evidence));
        Assert.NotNull(evidence);
        Assert.Equal(definitions.EnemySpells.ClassTiers[0][0], evidence.SpellKey);
        Assert.Equal(DaggerfallSpellTarget.SingleTargetAtRange, evidence.Target);
        Assert.Equal(DaggerfallCastOutcome.Released, evidence.Outcome);
        Assert.Single(session.Casting.PendingRangedFlights);
    }

    [Fact]
    public void Occluded_enemy_cannot_start_a_spell_release()
    {
        using Fixture fixture = new();
        DaggerfallSession session = fixture.Session;
        WorldPoint playerPosition = session.State.PlayerControl.Position
            ?? throw new InvalidOperationException("The fixture player has no position.");
        long imp = session.SpawnActor("imp", new ActorPose(playerPosition with { Z = playerPosition.Z - 10f }, 0f), level: 1);
        session.State.Actors.Get(imp).Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Magicka.Value)).SetCurrent(1000, clamp: true);
        fixture.Perception.Receipt = Receipt(new PerceptionPair(
            checked((ulong)imp), checked((ulong)DaggerfallActorIdentity.PlayerEntityId), 10d, 0d,
            PerceptionPairKind.Occluded, 0d));

        session.Update(new ProductUpdate(OuterUpdate(1), []));

        Assert.DoesNotContain(imp, session.LastEnemySpell);
        Assert.Empty(session.Casting.PendingRangedFlights);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DaggerfallSiteProfile inputs;
        private readonly List<string> releases = [];
        internal DaggerfallSession Session { get; }
        internal SpatialFake Spatial { get; }
        internal PerceptionFake Perception { get; }

        internal Fixture()
        {
            string root = TestData.RepositoryRoot;
            DaggerfallDefinitions definitions = TestPayload.Definitions;
            inputs = ReadInputs(root);
            ContentFake content = new(releases);
            PopulateContent(content, inputs);
            Spatial = SpatialFake.Create(releases);
            Perception = PerceptionFake.Create();
            EngineContextFake engine = EngineContextFake.Create(content, Spatial.Service,
                new AppearanceFake(releases), Perception.Service);
            Session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        }

        public void Dispose() => Session.Dispose();
    }
}
