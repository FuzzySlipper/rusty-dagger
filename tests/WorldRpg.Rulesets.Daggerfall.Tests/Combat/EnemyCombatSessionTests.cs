using WorldRpg.Kit.Combat;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>Enemy combat: attack policies, visibility-driven behavior and swing timing at the authored damage frame.</summary>
public sealed class EnemyCombatSessionTests
{
    [Fact]
    public void The_archer_carries_a_ranged_policy_its_donor_record_supports()
    {
        DaggerfallDefinitions definitions = TestPayload.Definitions;

        // The archer's policy is a fact about the source, not a preference: its published donor record
        // declares a ranged attack group and carries no melee damage range at all, so the attack it is
        // given is ranged and its own attacks stay empty.
        DaggerfallMobileDefinition archerMobile = definitions.Mobiles.Mobiles[141];
        Assert.Equal("archer", archerMobile.Actor);
        Assert.True(archerMobile.HasRangedAttack1, "the donor record must declare the archer's ranged attack");
        Assert.False(archerMobile.HasRangedAttack2, "the donor record must declare which ranged group the archer uses");
        Assert.Null(archerMobile.DamageRange);

        DaggerfallActorDefinition archer = definitions.RequireActor(new DaggerfallActorId("archer"));
        Assert.Equal("archer-shot", archer.ActionId);
        Assert.Empty(archer.Attacks);
        DaggerfallActionDefinition shot = definitions.Actions["archer-shot"];
        Assert.Equal("enemy-equipped-ranged", shot.Interpretation);
        // The actual carried bow supplies skill and damage, while the action owns cadence/range.
        Assert.Equal("equipped", shot.Skill);
        Assert.Null(shot.MinimumDamage);
        Assert.Null(shot.MaximumDamage);
        Assert.Equal(4, definitions.Items[new DaggerfallItemId("iron-short-bow")].Weapon!.MinimumDamage);
        Assert.Equal(18, definitions.Items[new DaggerfallItemId("iron-long-bow")].Weapon!.MaximumDamage);
        // A shot carries further than a swing, and the erratum that named the gap is gone: the capability
        // it recorded now exists, so leaving it would be a claim the corpus no longer supports.
        Assert.True(shot.Reach > definitions.Actions["monster-strike"].Reach, "a shot must carry further than a swing");
        // The thief is the opposite case: no donor damage range either, but the donor's own enemy setup
        // gives it a melee policy, which is why it is authored rather than dispositioned away.
        DaggerfallMobileDefinition thief = definitions.Mobiles.Mobiles[138];
        Assert.Null(thief.DamageRange);
        Assert.Equal("thief-strike", definitions.Actors[new DaggerfallActorId("thief")].ActionId);
    }

    [Fact]
    public void Every_placed_attacker_has_a_policy_keyed_on_a_skill_it_carries()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<DaggerfallActorId> swinging = [];
        foreach (AuthoredActor placement in inputs.Project.Actors.Values)
        {
            DaggerfallActorDefinition definition = definitions.RequireActor(placement.ActorId);
            // Every placed actor carries a policy. There is no exception list: the archer's ranged attack
            // is the capability this check was waiting for, and an actor placed without one is an oversight
            // rather than a disposition.
            Assert.NotNull(definition.ActionId);
            DaggerfallActionDefinition action = definitions.Actions[definition.ActionId!];
            Assert.Contains(action.Interpretation, new[] { "fixed-melee", "fixed-ranged", "enemy-equipped-melee", "enemy-equipped-ranged" });
            if (action.Interpretation is "enemy-equipped-melee" or "enemy-equipped-ranged")
            {
                // A class enemy swings what it has equipped: the weapon supplies the skill and damage.
                Assert.Equal("equipped", action.Skill);
                swinging.Add(placement.ActorId);
                continue;
            }
            // A swing either uses one of the actor's own authored damage ranges or carries authored
            // damage of its own; anything else would admit an attack with no damage frame.
            Assert.True(
                action.AttackRangeIndex is not null || (action.MinimumDamage is > 0 && action.MaximumDamage is > 0),
                $"'{placement.ActorId.Value}' swings with '{action.Id}', which names neither a damage range nor damage.");
            // A monster's swing is keyed on a skill its record carries; one keyed on a skill the actor
            // reads as zero is a swing the donor never describes.
            Assert.True(definition.Stats.Values[new DaggerfallStatId(action.Skill)] > 0, $"'{placement.ActorId.Value}' swings with '{action.Skill}', which its record does not carry.");
            swinging.Add(placement.ActorId);
        }

        Assert.Contains(new DaggerfallActorId("imp"), swinging);
        Assert.Contains(new DaggerfallActorId("giant-bat"), swinging);
        Assert.Contains(new DaggerfallActorId("orc"), swinging);
    }

    [Fact]
    public void Enemy_behavior_uses_engine_visibility_then_shared_combat_and_transitions_without_replaying_damage()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Visible, 1d));
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance, perception.Service);

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        double healthBefore = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        session.FacesPlayer(HoldActor(1));
        // The swing is decided on the admitted step; its authored damage frame hands it to the
        // published wind-up, and the blow lands on the player's body when that ends.
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.Equal(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        Assert.Equal(healthBefore, session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current);
        RunWindUp(session, 2, 1);
        double healthAfterAttack = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;
        Assert.True(healthAfterAttack < healthBefore);

        // The same swing cannot land twice, and a frame that never crosses lands nothing.
        session.Update(new ProductUpdate(OuterUpdate(WindUpEnd(1) + 1), []));
        Assert.Equal(healthAfterAttack, session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current);

        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 0d, PerceptionPairKind.FacingRejected, 0d));
        session.Update(new ProductUpdateState(.125f));
        Assert.Equal(EnemyBehaviorState.Search, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Occluded, 0d));
        session.Update(new ProductUpdateState(.125f));
        Assert.Equal(EnemyBehaviorState.Blocked, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);

        ActorState rat = session.State.Actors.Get(HoldActor(1));
        rat.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(-999, clamp: true);
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Visible, 1d));
        session.Update(new ProductUpdateState(.125f));
        Assert.Equal(EnemyBehaviorState.Dead, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
    }

    [Fact]
    public void Lethal_enemy_resolution_does_not_activate_a_corpse_from_the_same_step()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        PerceptionFake perception = PerceptionFake.Create();
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance, perception.Service);
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));

        WorldPoint playerPosition = session.State.PlayerControl.Position ?? throw new InvalidOperationException("The test session has no player position.");
        long corpse = session.SpawnActor("rat", new ActorPose(playerPosition with { Z = playerPosition.Z - 1f }, 0f));
        session.State.Actors.Get(corpse).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60; // classic damage floors at zero; stage a swing this fixture can rely on
        session.Strike(new ExplicitMeleeRequest(1, corpse, 1, 1, .125));
        Assert.True(session.Corpses.ContainsKey(corpse));

        session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        AimActivationAt(session, corpse);
        perception.Receipt = Receipt(
            new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Visible, 1d),
            new PerceptionPair(1, checked((ulong)corpse), 1d, 1d, PerceptionPairKind.Visible, 1d));
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        session.FacesPlayer(HoldActor(1));
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        for (ulong step = 2; step < WindUpEnd(1); step++) session.Update(new ProductUpdate(OuterUpdate(step), []));
        Assert.False(session.State.Actors.Player.IsDefeated);

        // The interaction asked for in the update whose blow kills the player opens nothing.
        session.Update(new ProductUpdate(OuterUpdate(WindUpEnd(1)), [
            .. Tap("interact"),
        ]));

        Assert.True(session.State.Actors.Player.IsDefeated);
        Assert.Null(session.OpenLoot);
        Assert.False(session.ActivationPanel.View.Applied);
    }

    [Fact]
    public void A_player_swing_is_admitted_while_an_enemy_swing_at_the_player_waits_for_its_frame()
    {
        List<string> releases = [];
        (DaggerfallSession session, AppearanceFake appearance, _) = VisibleEnemySession(releases);
        using DaggerfallSession disposable = session;
        double healthBefore = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;

        // The enemy decides a hitting swing; its damage frame has not been reached.
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.Equal(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);

        // The player swings while that strike is still in flight. The swing is admitted in this update
        // and starts the player's own cooldown; the enemy's strike has still not landed.
        Assert.True(session.State.Kit.AttackExecution.IsReady(DaggerfallActorIdentity.PlayerEntityId, 1, 2));
        session.Update(new ProductUpdate(OuterUpdate(2), AttackTap));
        session.Update(new ProductUpdate(OuterUpdate(3), []));
        Assert.NotNull(session.State.Kit.Targeting.LastEvidence);
        Assert.False(session.State.Kit.AttackExecution.IsReady(DaggerfallActorIdentity.PlayerEntityId, 1, 4));
        Assert.Equal(healthBefore, session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current);

        // The enemy's strike lands at its own frame and wind-up, independently of the player's swing.
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        session.Update(new ProductUpdate(OuterUpdate(4), []));
        RunWindUp(session, 5, 1);
        Assert.True(session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current < healthBefore);
    }

    [Fact]
    public void A_lethal_enemy_blow_in_the_same_update_resolves_before_a_deferred_player_swing()
    {
        List<string> releases = [];
        (DaggerfallSession session, AppearanceFake appearance, _) = VisibleEnemySession(releases);
        using DaggerfallSession disposable = session;

        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.Equal(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        for (ulong step = 3; step < WindUpEnd(1); step++) session.Update(new ProductUpdate(OuterUpdate(step), []));

        // The swing asked for in the update whose blow kills the player is never made.
        session.Update(new ProductUpdate(OuterUpdate(WindUpEnd(1)), [
            .. Tap("attack"),
        ]));

        Assert.True(session.State.Actors.Player.IsDefeated);
        Assert.Null(session.State.Kit.Targeting.LastEvidence);
    }

    /// <summary>The step of a lethal blow ends early, but whoever asked for a step before the blow landed still walks (#13020).</summary>
    [Fact]
    public void Everyone_walks_on_once_in_the_step_whose_blow_kills_the_player_as_in_any_other()
    {
        EngineContextFake? engine = null;
        (DaggerfallSession session, _, PerceptionFake perception) = VisibleEnemySession([], out SpatialFake spatial, engineCreated: created => engine = created);
        using DaggerfallSession disposable = session;
        PlanarNavCell[] way = [default(PlanarNavCell) with { X = 1 }, default(PlanarNavCell) with { X = 2 }];
        spatial.NavigationResult = request => new(way, new NavigationPathEdge[] { new(NavigationEdgeKind.Walk), new(NavigationEdgeKind.Walk) },
            NavigationPathOutcome.Reached, request.Target, default, default, 1f, 1, 1, 1, 1, false, default, default, default);
        // Another comes from further off while the first one strikes.
        WorldPoint player = session.State.PlayerControl.Position!.Value;
        long comes = session.SpawnActor("rat", new ActorPose(player with { Z = player.Z - 12f }, 0f));
        session.EnemyBehavior.MakeHostile(comes);
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Visible, 1d),
            new PerceptionPair((ulong)comes, 1, 12d, 1d, PerceptionPairKind.Visible, 12d));
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        for (ulong step = 2; step <= WindUpEnd(1); step++)
        {
            Assert.False(session.State.Actors.Player.IsDefeated);
            int before = engine!.Crowd.Steps;
            session.Update(new ProductUpdate(OuterUpdate(step), []));
            Assert.Equal(before + 1, engine.Crowd.Steps);
            Assert.Equal(EnemyBehaviorState.Chase, session.EnemyBehavior.LastEvidence[comes].State);
        }
        Assert.True(session.State.Actors.Player.IsDefeated);
    }

    [Fact]
    public void Grounded_rat_melee_aim_uses_its_visible_body_above_the_floor()
    {
        DaggerfallSiteProfile inputs = ReadInputs(TestData.RepositoryRoot);
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        Dictionary<long, DaggerfallActorDefinition> authored = inputs.Project.Actors.Values.ToDictionary(
            placement => placement.EntityId, placement => definitions.RequireActor(placement.ActorId));
        DaggerfallTargetingPolicy policy = new(authored, DaggerfallTuning.Defaults.MeleeTargeting, TestSessions.Sight(authored, () => inputs));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases),
            PerceptionFake.Create().Service);
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));

        ActorState rat = session.State.Actors.Get(HoldActor(40));
        Assert.True(definitions.Walks(authored[rat.DurableId]));
        Assert.Equal(rat.Position.ToVector().Y + inputs.ActorSprites[rat.DurableId].Size.Y * .5f,
            policy.AimPoint(rat).Y, 4);
        ActorState imp = session.State.Actors.Get(HoldActor(41));
        Assert.False(definitions.Walks(authored[imp.DurableId]));
        Assert.Equal(imp.Position.ToVector(), policy.AimPoint(imp));
    }

    [Fact]
    public void The_immediate_resolver_refuses_an_enemy_swing()
    {
        List<string> releases = [];
        (DaggerfallSession session, _, _) = VisibleEnemySession(releases);
        using DaggerfallSession disposable = session;

        // One resolver owns enemy swings; the in-step path is the player's, and
        // accepting an enemy here would silently restore the old timing.
        Assert.Throws<ArgumentException>(() => session.Strike(new ExplicitMeleeRequest(HoldActor(1), 1, 1, 1, .125)));
    }

    [Fact]
    public void A_save_taken_mid_swing_keeps_the_charge_and_never_replays_the_strike()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        ResolvedCompositionIdentity composition = TestSessions.Resolve(FullContent(root), new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        List<string> releases = [];
        DaggerfallSavePayload saved;
        using (DaggerfallSession original = VisibleEnemySession(releases).Session)
        {
            original.Update(new ProductUpdate(OuterUpdate(1), []));
            saved = DaggerfallSavePayload.Read(original.CaptureSave());
        }

        // The decision charged the attack before the save, and the swing itself is
        // transient: the resumed session must not replay damage it never saw land.
        Assert.Contains(saved.CombatCooldowns, cooldown => cooldown.AttackerId == HoldActor(1));
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Visible, 1d));
        AppearanceFake resumedAppearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, resumedAppearance, perception.Service);
        using DaggerfallSession resumed = DaggerfallSession.Restore(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults, composition), DaggerfallSavePayload.Encode(saved));
        long resumedHealth = PlayerHealth(resumed);
        resumed.Touches(DaggerfallActorIdentity.PlayerEntityId);

        resumed.Update(new ProductUpdate(OuterUpdate(2), []));
        RunWindUp(resumed, 3, 1);

        Assert.Equal(resumedHealth, PlayerHealth(resumed));
    }

    /// <summary>
    /// Den #11228, R11228-1: a fighter that chases into reach rests standing at its attack, so its strike returns it to
    /// its combat idle, not to the run it chased in on.
    /// </summary>
    [Fact]
    public void A_strike_begun_at_the_end_of_a_chase_returns_the_fighter_to_its_idle()
    {
        List<string> releases = [];
        (DaggerfallSession session, _, PerceptionFake perception) = VisibleEnemySession(releases, out SpatialFake spatial, distance: 5d);
        using DaggerfallSession disposable = session;
        // Its way to the player lies clear, so it runs.
        PlanarNavCell[] path = [new(0, 0, 0), new(1, 0, 0)];
        spatial.NavigationResult = request => new(path, new NavigationPathEdge[] { new(NavigationEdgeKind.Walk), new(NavigationEdgeKind.Walk) },
            NavigationPathOutcome.Reached, request.Target, path[1], NavigationEdgeKind.Walk, 0, 1, 2, 1, 1, false, default, default, default);
        ActorState enemy = session.State.Actors.Get(HoldActor(1));
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.Equal(EnemyBehaviorState.Chase, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        // It sets off a step after it first goes for the player.
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        Assert.Equal(ActorActivityKind.Move, enemy.Activity.At(1, 2).Kind);

        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Visible, 1d));
        session.Update(new ProductUpdate(OuterUpdate(3), []));
        Assert.Equal(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        ActorActivity strike = enemy.Activity.At(1, 3);
        Assert.Equal(ActorActivityKind.Strike, strike.Kind);

        ulong after = strike.StartedStep + strike.Steps;
        for (ulong step = 4; step <= after; step++) session.Update(new ProductUpdate(OuterUpdate(step), []));
        Assert.Equal(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        Assert.Equal(ActorActivityKind.Idle, enemy.Activity.At(1, after).Kind);
    }

    /// <summary>
    /// Den #11353, R11353-1: a perched flyer whose target appears within its reach takes off first and strikes only once its
    /// take-off has played, so no admitted strike is ever drawn over by the take-off.
    /// </summary>
    [Fact]
    public void A_perched_flyer_with_its_target_in_reach_takes_off_before_it_strikes()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        PerceptionFake perception = PerceptionFake.Create();
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance, perception.Service);
        DaggerfallTuning tuning = DaggerfallTuning.Defaults with { Flight = new(.05d, .5d, .1d) };
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, tuning));
        WorldPoint playerPosition = session.State.PlayerControl.Position ?? throw new InvalidOperationException("The test session has no player position.");
        long batId = session.SpawnActor("giant-bat", new ActorPose(playerPosition with { Z = playerPosition.Z - 1f }, 0f));
        ActorState bat = session.State.Actors.Get(batId);
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        session.FacesPlayer(batId);

        // Unseen, it rests until it perches.
        ulong step = 0;
        for (int i = 0; i < 12; i++) session.Update(new ProductUpdate(OuterUpdate(++step), []));
        Assert.Equal(ActorActivityKind.Perch, bat.Activity.At(1, step).Kind);

        // Its target appears within reach: it takes off, with no strike admitted while it rises.
        perception.Receipt = Receipt(new PerceptionPair(checked((ulong)batId), 1, 1d, 1d, PerceptionPairKind.Visible, 1d));
        session.Update(new ProductUpdate(OuterUpdate(++step), []));
        ActorActivity takeOff = bat.Activity.At(1, step);
        Assert.Equal(ActorActivityKind.TakeOff, takeOff.Kind);
        for (; step < takeOff.StartedStep + takeOff.Steps - 1;)
        {
            session.Update(new ProductUpdate(OuterUpdate(++step), []));
            Assert.Null(bat.Attack.Pending);
            Assert.Equal(ActorActivityKind.TakeOff, bat.Activity.At(1, step).Kind);
        }

        // Up, its first strike follows, drawn as the strike it is.
        ulong struckAt = 0;
        for (int i = 0; i < 30 && struckAt == 0; i++)
        {
            session.Update(new ProductUpdate(OuterUpdate(++step), []));
            if (bat.Attack.Pending is not null) struckAt = step;
        }
        Assert.NotEqual(0UL, struckAt);
        Assert.Equal(ActorActivityKind.Strike, bat.Activity.At(1, struckAt).Kind);
    }

    /// <summary>Den #11228: an enemy that stops rests moving for a moment yet while its state has it go somewhere, and idle at once in any other; death is its own line.</summary>
    [Theory]
    [InlineData("Chase", ActorActivityKind.Move)]
    [InlineData("Search", ActorActivityKind.Move)]
    [InlineData("Retreat", ActorActivityKind.Move)]
    [InlineData("Strafe", ActorActivityKind.Move)]
    [InlineData("Flee", ActorActivityKind.Move)]
    [InlineData("Blocked", ActorActivityKind.Move)]
    [InlineData("Wait", ActorActivityKind.Move)]
    [InlineData("Idle", ActorActivityKind.Idle)]
    [InlineData("Attack", ActorActivityKind.Idle)]
    [InlineData("TargetLost", ActorActivityKind.Idle)]
    [InlineData("Unloaded", ActorActivityKind.Idle)]
    [InlineData("Dead", null)]
    public void Each_behaviour_state_rests_moving_or_standing(string state, ActorActivityKind? rest) =>
        Assert.Equal(rest, DaggerfallEnemyBehaviorModule.RestFor(Enum.Parse<EnemyBehaviorState>(state)));

    [Fact]
    public void An_enemy_whose_target_leaves_its_reach_in_its_swing_carries_it_through_misses_and_then_gives_chase()
    {
        List<string> releases = [];
        EngineContextFake engine = null!;
        (DaggerfallSession session, AppearanceFake appearance, PerceptionFake perception) = VisibleEnemySession(releases, engineCreated: created => engine = created);
        using DaggerfallSession disposable = session;
        long healthBefore = PlayerHealth(session);
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        // Still visible, but beyond the authored reach, where its swing meets nobody.
        session.Touches();
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 5d, 1d, PerceptionPairKind.Visible, 5d));
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        Assert.Equal(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        Assert.NotNull(session.State.Actors.Get(HoldActor(1)).Attack.Pending);
        RunWindUp(session, 3, 1);

        Assert.Equal(healthBefore, PlayerHealth(session));
        Assert.DoesNotContain(engine.EmittedAudio, cue => cue.SignalId.Split('.').Last().StartsWith("hit", StringComparison.Ordinal));
        ulong after = WindUpEnd(1);
        for (int step = 0; step < 120 && session.EnemyBehavior.LastEvidence[HoldActor(1)].State == EnemyBehaviorState.Attack; step++)
            session.Update(new ProductUpdate(OuterUpdate(++after), []));
        Assert.Equal(EnemyBehaviorState.Chase, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
    }

    [Fact]
    public void An_enemy_defeated_mid_swing_never_lands_its_strike()
    {
        List<string> releases = [];
        (DaggerfallSession session, AppearanceFake appearance, _) = VisibleEnemySession(releases);
        using DaggerfallSession disposable = session;
        long healthBefore = PlayerHealth(session);
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        session.Update(new ProductUpdate(OuterUpdate(1), []));

        session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(-999, clamp: true);
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        RunWindUp(session, 3, 1);

        Assert.Equal(EnemyBehaviorState.Dead, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        Assert.Equal(healthBefore, PlayerHealth(session));
    }

    [Fact]
    public void A_multi_step_update_does_not_damage_inside_the_deciding_update()
    {
        List<string> releases = [];
        (DaggerfallSession session, _, _) = VisibleEnemySession(releases);
        using DaggerfallSession disposable = session;
        long healthBefore = PlayerHealth(session);

        // Three admitted catch-up steps own one swing, and none of them damages: the
        // strike still waits for its authored frame.
        ProductUpdateFacts facts = new(ProductLifecycleState.Running, 1, 1, 1, 1, 60, 3, 0, 1d / 60d);
        session.Update(new ProductUpdate(facts, []));

        Assert.Equal(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        Assert.Equal(healthBefore, PlayerHealth(session));
    }

    [Fact]
    public void An_enemy_swing_lands_once_at_its_damage_frame_and_never_on_the_decision_update()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Visible, 1d));
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance, perception.Service);
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        double healthBefore = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);
        session.FacesPlayer(HoldActor(1));

        // The update that decides the swing carries no damage: nothing has been struck
        // until the authored damage frame is reached.
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.Equal(EnemyBehaviorState.Attack, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        Assert.Equal(healthBefore, session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current);

        session.Update(new ProductUpdate(OuterUpdate(2), []));
        RunWindUp(session, 3, 1);
        double healthAfterImpact = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;
        Assert.True(healthAfterImpact < healthBefore);

        // The same frame cannot land a second time.
        session.Update(new ProductUpdate(OuterUpdate(WindUpEnd(1) + 1), []));
        Assert.Equal(healthAfterImpact, session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current);
    }

    [Fact]
    public void An_enemy_swing_cancelled_before_its_damage_frame_never_lands_late()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 1d, PerceptionPairKind.Visible, 1d));
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance, perception.Service);
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        double healthBefore = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;
        session.Touches(DaggerfallActorIdentity.PlayerEntityId);

        session.Update(new ProductUpdate(OuterUpdate(1), []));
        // Losing sight cancels the swing; a crossing from the already-playing animation
        // must not land the strike the attacker is no longer making.
        perception.Receipt = Receipt(new PerceptionPair((ulong)HoldActor(1), 1, 1d, 0d, PerceptionPairKind.Occluded, 0d));
        session.Update(new ProductUpdate(OuterUpdate(2), []));
        Assert.Equal(EnemyBehaviorState.Search, session.EnemyBehavior.LastEvidence[HoldActor(1)].State);
        RunWindUp(session, 3, 1);

        Assert.Equal(healthBefore, session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current);
    }
}
