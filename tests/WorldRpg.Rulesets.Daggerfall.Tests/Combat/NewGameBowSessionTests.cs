using Rusty.Engine.Debugging;
using System.Numerics;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.Targeting;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Policies;
using UniqueInventoryItem = WorldRpg.Kit.Inventory.UniqueInventoryItem;
using EquipmentSlotId = WorldRpg.Kit.Inventory.EquipmentSlotId;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class NewGameBowSessionTests
{
    [Theory]
    [InlineData(4d)]
    [InlineData(9.5d)]
    public void A_new_archer_targets_beyond_melee_reach_and_spends_one_starting_arrow(double distance)
    {
        using Fixture f = new(distance);
        var action = f.Game.PlaytestAction("attack");
        Assert.True(action.Available, action.Reason);
        double fatigue = f.Game.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current;

        f.Loose();

        TargetingEvidence targeting = Assert.IsType<TargetingEvidence>(f.Game.State.Kit.Targeting.LastEvidence);
        Assert.Equal(Fixture.Target, targeting.SelectedTargetId);
        Assert.Equal(TestPayload.Definitions.Actions["bow-shot"].Reach,
            targeting.Request.Observers.Span[0].MaximumDistance);
        Assert.Equal(23UL, f.Arrows().Quantity);
        Assert.Equal(fatigue - 11, f.Game.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current);
        Assert.NotNull(f.Game.State.Actors.Player.Attack.Pending);
    }

    [Fact]
    public void A_new_archer_cannot_select_a_target_beyond_the_authored_bow_reach_and_an_arrow_loosed_there_harms_nothing()
    {
        using Fixture f = new(TestPayload.Definitions.Actions["bow-shot"].Reach!.Value + 1);
        double health = f.Game.State.Actors.Get(Fixture.Target).Stats.GetTrack(TrackId.Parse("health")).Current;

        f.Loose();

        Assert.Null(Assert.IsType<TargetingEvidence>(f.Game.State.Kit.Targeting.LastEvidence).SelectedTargetId);
        // Nothing selected does not refuse the shot: the arrow is loosed along the look and meets what it meets.
        Assert.NotNull(f.Game.State.Actors.Player.Attack.Pending);
        Assert.Equal(23UL, f.Arrows().Quantity);
        Assert.Equal(health, f.Game.State.Actors.Get(Fixture.Target).Stats.GetTrack(TrackId.Parse("health")).Current);
    }

    [Fact]
    public void A_new_archer_without_arrows_refuses_the_shot_before_spending_fatigue()
    {
        using Fixture f = new(4);
        InventoryStackId stack = f.Arrows().Id;
        f.Game.State.Inventory.Consume(new InventoryConsume(stack, 24));
        f.Game.State.ItemInstances.RemoveStack(DaggerfallItemOwner.Player, stack);
        double fatigue = f.Game.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current;
        var action = f.Game.PlaytestAction("attack");
        Assert.False(action.Available);
        Assert.Equal("EmptyQuiver", action.Reason);

        f.Attack();

        Assert.Null(f.Game.State.Actors.Player.Attack.Pending);
        Assert.Equal(fatigue, f.Game.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current);
        using var observation = JsonDocument.Parse(f.Game.Commands<PlaytestDebugModule>().Observe().Message);
        Assert.Equal("AttackRejected:EmptyQuiver", observation.RootElement.GetProperty("lastCombatEvent").GetProperty("kind").GetString());
    }

    [Fact]
    public void The_starting_bow_plays_its_admitted_animation_and_releases_the_shared_arrow_flight()
    {
        using Fixture f = new(4);
        f.Attack();
        var bow = f.Inputs.ClassicPresentation.Weapons["weapon.bow"];
        var strike = bow.Actions["strikeDown"];
        // The draw plays the frames before the hit, and the shot looses once it is drawn and let go.
        Assert.Equal((strike.Sequence ?? Enumerable.Range(strike.FrameStart, strike.FrameCount).ToArray()).Take(NormalizedClassicWeapon.BowWeaponHitFrame),
            f.Appearance.PlaybackRequests.Last().Frames.ToArray().Select(frame => (int)frame.FrameId));

        f.Drawn();
        for (int step = 0; step < 240 && f.Game.State.Actors.Player.Attack.Pending is not null; step++) f.Advance();
        Assert.Null(f.Game.State.Actors.Player.Attack.Pending);
        var arrow = Assert.Single(f.Inputs.ClassicPresentation.WorldVisuals, visual => visual.MediaId == "visual.missile.arrow");
        Assert.Contains(f.Appearance.Snapshots.Last(), fact => ReferenceEquals(fact.Appearance, f.Appearance.StaticMeshByPath[arrow.Path]));
        Assert.Equal(23UL, f.Arrows().Quantity);
    }

    [Fact]
    public void The_last_normalized_starting_arrow_retires_its_player_metadata()
    {
        using Fixture f = new(4);
        InventoryStackId stack = f.Arrows().Id;
        f.Game.State.Inventory.Consume(new InventoryConsume(stack, 23));

        f.Loose();

        Assert.DoesNotContain(f.Game.State.Inventory.Read().Stacks, item => item.Id == stack);
        Assert.Throws<InvalidOperationException>(() => f.Game.State.ItemInstances.RequireStack(DaggerfallItemOwner.Player, stack));
        Assert.NotNull(f.Game.State.Actors.Player.Attack.Pending);
        // The current save must not retain an orphan instance for a consumed stack.
        _ = DaggerfallSavePayload.Read(f.Game.CaptureSave());
    }

    /// <summary>A new archer's game with the starting bow drawn at a target a given distance ahead.</summary>
    [Fact]
    public void A_bow_raises_no_guard_and_a_held_block_says_why()
    {
        using Fixture f = new(5);

        f.Advance(Input(InputEventKind.MappedDigital, InputEdge.Pressed, x: 1, phase: InputPhase.Pressed, intent: "block"));
        f.Advance();

        Assert.False(f.Game.PlayerGuardRaised);
        Assert.Equal(new DaggerfallInputRefusal("Block", false, "a bow has no guard"), f.Game.InputRefusals.Latest);
    }

    internal sealed class Fixture : IDisposable
    {
        internal static readonly long Target = HoldActor(40);
        internal DaggerfallSession Game { get; }
        internal SpatialFake Spatial { get; }
        private ulong step;
        internal DaggerfallSiteProfile Inputs { get; }
        internal AppearanceFake Appearance { get; }
        private readonly DaggerfallSession title;

        /// <param name="random">The session's random service; the lowest draw on every percentile by default.</param>
        internal Fixture(double distance, IRandomService? random = null)
        {
            var inputs = ReadInputs(TestData.RepositoryRoot);
            Inputs = inputs;
            List<string> releases = [];
            ContentFake content = new(releases);
            PopulateContent(content, inputs);
            var spatial = SpatialFake.Create(inputs.Geometry.Spatial[0].Sha256, releases);
            spatial.KeepPosition = true;
            Spatial = spatial;
            var perception = PerceptionFake.Create();
            perception.Responder = request =>
            {
                var observer = request.Observers.Span[0];
                if (observer.Entity != DaggerfallActorIdentity.PlayerEntityId) return Receipt();
                var targets = request.Targets.ToArray().Where(item => (ulong)item.Entity == (ulong)Target).ToArray();
                if (targets.Length == 0) return Receipt();
                var target = targets[0];
                double separation = Vector3.Distance(observer.Origin, target.Center);
                return separation <= observer.MaximumDistance
                    ? Receipt(new PerceptionPair(observer.Entity, target.Entity, separation, 1, PerceptionPairKind.Visible, separation))
                    : Receipt();
            };
            Appearance = new AppearanceFake(releases);
            var engine = EngineContextFake.Create(content, spatial.Service, Appearance, perception.Service,
                random: random ?? RandomMinimum.Create());
            title = DaggerfallSession.StartNew(engine.Context, new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults));
            NewGameSessionTests.Commit(title, "class13");
            Game = Assert.IsType<DaggerfallSession>(title.CreateNewGame());
            Game.ApplyProductMode(ProductMode.Playing);
            var bow = Game.State.Inventory.Read().UniqueItems.Single(item => item.Definition.Value == "template-130-iron");
            var move = Game.EquipmentMoves.MoveToSlot(new UniqueInventoryItem(bow.Entity.Value, new InventoryItemId(bow.Definition.Value)),
                new EquipmentSlotId("right-hand"));
            Assert.Equal(EquipmentMoveOutcome.Applied, move.Outcome);
            // Equipment must settle through admitted gameplay before this fixture tests bow release.
            for (int tick = 0; tick <= (int)Math.Ceiling(move.Change!.Timing.RightHandMilliseconds * .06); tick++) Advance();
            var origin = Game.State.PlayerControl.Position!.Value.ToVector();
            float bodyHeight = inputs.ActorSprites[Target].Size.Y * .5f;
            Game.State.Actors.Get(Target).ApplyPose(new ActorPose(
                WorldPoint.From(origin - Vector3.UnitZ * (float)distance - Vector3.UnitY * bodyHeight), 0));
            Game.State.PlayerControl.YawRadians = 0;
            Game.State.PlayerControl.PitchRadians = 0;
            Advance();
        }

        internal InventoryStack Arrows() => Assert.Single(Game.State.Inventory.Read().Stacks,
            item => item.Definition.Value == "template-131");

        internal void Advance(params ProductInputEvent[] input) => Game.Update(new ProductUpdate(OuterUpdate(++step), input));
        internal void Attack() => Game.Update(new ProductUpdate(OuterUpdate(++step), AttackTap));

        /// <summary>Advances until the tapped bow is drawn and its shot admitted.</summary>
        internal void Drawn()
        {
            for (int tick = 0; tick < 240 && Game.State.Actors.Player.Attack.Pending is null; tick++) Advance();
        }

        /// <summary>A tap, carried through the draw to the shot.</summary>
        internal void Loose()
        {
            Attack();
            Drawn();
        }

        public void Dispose() { Game.Dispose(); title.Dispose(); }
    }
}
