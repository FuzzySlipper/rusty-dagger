using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Host;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class ActionDrivenTimeSessionTests
{
    [Fact]
    public void Held_observations_accept_look_menus_and_preferences_without_advancing_the_world()
    {
        using Fixture f = new();
        f.Step(); // Establish grounding through the ordinary controller.
        f.Session.State.PlayerControl.Motion = f.Session.State.PlayerControl.Motion with
        { ControlledVelocity = new System.Numerics.Vector3(0, -.5f, 0) }; // Engine ground adhesion is not activity.
        f.Observe(Ui("""{"action":"action-driven-time","enabled":true}"""));
        Assert.True(f.Session.PlayerTimeHeld);
        int steps = f.Spatial.StepCalls;
        var position = f.Session.State.PlayerControl.Position;
        float yaw = f.Session.State.PlayerControl.YawRadians;
        double health = f.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current;
        string calendar = f.Engine.PublishedNested("calendar", "time")!;
        f.Observe(Input(InputEventKind.PointerDelta, x: 30));
        f.Observe(Input(InputEventKind.ControllerAxis, x: .5f) with { ControllerAxis = ControllerAxis.Axis2 });
        Assert.NotEqual(yaw, f.Session.State.PlayerControl.YawRadians);
        Assert.Equal(position, f.Session.State.PlayerControl.Position);
        Assert.Equal(steps, f.Spatial.StepCalls);
        Assert.Equal(health, f.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).Current);
        Assert.Equal(calendar, f.Engine.PublishedNested("calendar", "time"));
        Assert.True(f.Session.PlayerTimeHeld);
        Assert.True(DaggerfallControlSettings.Parse(f.Session.TakePlayerPreferencesSave()!).ActionDrivenTime);
        f.Observe(Input(InputEventKind.MappedDigital, InputEdge.Pressed, x: 1, phase: InputPhase.Pressed, intent: "inventory"));
        Assert.Equal("inventory", f.Engine.PublishedNested("panelRequest", "panel"));
        Assert.Equal(steps, f.Spatial.StepCalls);
        f.Observe(Ui("""{"action":"menu","open":true}"""));
        f.Observe(Ui("""{"action":"action-driven-time","enabled":false}"""));
        Assert.False(f.Session.PlayerTimeHeld);
        // Action-driven play no longer holds the world, but the open menu still does.
        Assert.Equal(0, f.Engine.GameplayTime.Read().Rate);
        Assert.False(DaggerfallControlSettings.Parse(f.Session.CapturePlayerPreferences()).ActionDrivenTime);
        f.Observe(Ui("""{"action":"menu","open":false}"""));
        Assert.Equal(1, f.Engine.GameplayTime.Read().Rate);
    }

    [Fact]
    public void Speed_brought_from_a_lift_that_was_left_keeps_time_running_and_riding_one_does_not()
    {
        using Fixture f = new();
        f.Step();
        f.Observe(Ui("""{"action":"action-driven-time","enabled":true}"""));
        Assert.True(f.Session.PlayerTimeHeld);
        CharacterMotion left = f.Session.State.PlayerControl.Motion with { SupportPointVelocity = new(2f, 0f, 0f) };
        f.Session.State.PlayerControl.Motion = left;
        f.Observe();
        Assert.False(f.Session.PlayerTimeHeld);
        f.Session.State.PlayerControl.Motion = left with { SupportEntityPresent = true, SupportEntity = 7 };
        f.Observe();
        Assert.True(f.Session.PlayerTimeHeld);
    }

    [Fact]
    public void Movement_and_attack_wake_time_and_stop_after_release_or_action_completion()
    {
        using Fixture f = new();
        f.Step();
        f.Observe(Ui("""{"action":"action-driven-time","enabled":true}"""));
        f.Observe(Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.KeyW));
        Assert.False(f.Session.PlayerTimeHeld);
        f.Step();
        Assert.NotEqual(System.Numerics.Vector2.Zero, f.Spatial.StepRequests.Last().Command.PlanarIntent);
        f.Observe(Input(InputEventKind.Key, InputEdge.Released, keyboard: KeyboardControl.KeyW));
        Assert.True(f.Session.PlayerTimeHeld);
        double before = f.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current;
        f.Observe(AttackTap);
        f.Observe();
        Assert.False(f.Session.PlayerTimeHeld);
        Assert.Equal(before, f.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current);
        f.Step();
        double after = f.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current;
        Assert.True(after < before);
        Assert.False(f.Session.PlayerTimeHeld);
        // Time runs through the attack's whole motion, by the rules' clock, and holds again once it has ended.
        WorldRpg.Rulesets.Daggerfall.Modules.Combat.DaggerfallAttackTiming motion = FastAttack(f.Session);
        for (int step = 0; step < (int)(motion.Duration * 60d) - 2; step++)
        {
            f.Step();
            Assert.False(f.Session.PlayerTimeHeld);
        }
        for (int step = 0; step < 6; step++) f.Step();
        Assert.True(f.Session.PlayerTimeHeld);
        f.Observe();
        Assert.Equal(after, f.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current);
        f.Observe(Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.Space));
        Assert.False(f.Session.PlayerTimeHeld);
        f.Observe(Input(InputEventKind.Key, InputEdge.Released, keyboard: KeyboardControl.Space));
        f.Step();
        Assert.True(f.Spatial.StepRequests.Last().Command.JumpPressed);
        f.Observe(Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.ControlLeft));
        Assert.False(f.Session.PlayerTimeHeld);
        f.Step();
        // The fake leaves stance unchanged, like a controller unable to perform the requested change.
        // A blocked stance request consumes one attempt rather than keeping time running forever.
        Assert.True(f.Session.PlayerTimeHeld);
        // Crouch is a toggle: letting the key go asks nothing, so time stays held; the next press wakes it again.
        f.Observe(Input(InputEventKind.Key, InputEdge.Released, keyboard: KeyboardControl.ControlLeft));
        Assert.True(f.Session.PlayerTimeHeld);
        f.Observe(Input(InputEventKind.Key, InputEdge.Pressed, keyboard: KeyboardControl.ControlLeft));
        Assert.False(f.Session.PlayerTimeHeld);
        f.Step();
        Assert.True(f.Session.PlayerTimeHeld);
    }

    [Fact]
    public void Applying_preferences_and_mode_changes_reselects_the_time_policy()
    {
        using Fixture f = new();
        DaggerfallControlSettings settings = new();
        settings.SetActionDrivenTime(true);
        f.Session.ApplyPlayerPreferences(settings.Serialize());
        f.Step();
        Assert.True(f.Session.PlayerTimeHeld);
        f.Session.ApplyProductMode(ProductMode.Title);
        f.Observe();
        Assert.Equal(1, f.Engine.GameplayTime.Read().Rate);
        f.Session.ApplyProductMode(ProductMode.Playing);
        f.Observe();
        Assert.True(f.Session.PlayerTimeHeld);
        f.Session.ApplyPlayerPreferences(null);
        f.Observe();
        Assert.Equal(1, f.Engine.GameplayTime.Read().Rate);
    }

    [Fact]
    public void A_death_keeps_world_time_running_until_its_fade_is_black_then_holds_it()
    {
        using Fixture f = new();
        f.Step();
        f.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0);
        f.Session.ApplyProductMode(ProductMode.Dead);
        f.Observe();
        // The fade runs on admitted steps; a world held at rate 0 would admit none and never open the death screen.
        Assert.Equal(1, f.Engine.GameplayTime.Read().Rate);
        Assert.Equal(0d, f.Session.DeathView.Fade);
        for (int step = 0; step < 121; step++) f.Step();
        Assert.Equal(1d, f.Session.DeathView.Fade);
        Assert.Equal(0, f.Engine.GameplayTime.Read().Rate);
    }

    [Fact]
    public void Host_quick_load_preserves_the_saved_player_preference_during_a_held_update()
    {
        var inputs = ReadInputs(TestData.RepositoryRoot);
        List<string> releases = [];
        ContentFake content = new(releases); PopulateContent(content, inputs);
        var spatial = SpatialFake.Create(releases);
        var engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        TestDaggerfallRuleset ruleset = new(videosEnabled: false);
        ProductInputConfiguration input = new(default, default, ReadOnlyMemory<ProductInputDescriptor>.Empty, ReadOnlyMemory<ProductInputMapping>.Empty);
        using WorldRpgProduct product = new(new ProductCreateContext(engine.Context, FullContent(TestData.RepositoryRoot), input),
            ruleset, new GameBundleId("daggerfall.classic"));
        product.Start();
        NewGameSessionTests.Commit(RunningSession(product));
        product.Begin();
        product.Update(new ProductUpdate(OuterUpdate(1), []));
        ProductUpdateFacts held = new(ProductLifecycleState.Running, 1, 1, 1, 2, 60, 0, 0, 1d / 60d, true, 0, 0, .02);
        product.Update(new ProductUpdate(held, [Ui("""{"action":"action-driven-time","enabled":true}""")]));
        Assert.True(RunningSession(product).ActionDrivenPlay);
        product.Update(new ProductUpdate(held, [Ui("""{"action":"save-game"}""")]));
        DaggerfallSession saved = RunningSession(product);
        product.Update(new ProductUpdate(held, [Ui("""{"action":"load-game"}""")]));
        FinishLoading(product, held);
        Assert.NotSame(saved, RunningSession(product));
        Assert.True(RunningSession(product).ActionDrivenPlay);
        product.Update(new ProductUpdate(held, []));
        product.Update(new ProductUpdate(OuterUpdate(2), [])); // Re-establish the loaded controller's grounding.
        Assert.True(RunningSession(product).PlayerTimeHeld);
    }

    [Theory]
    [InlineData("{\"action\":\"action-driven-time\",\"enabled\":true}", true)]
    [InlineData("{\"action\":\"action-driven-time\",\"enabled\":false}", true)]
    [InlineData("{\"action\":\"action-driven-time\"}", false)]
    [InlineData("{\"action\":\"action-driven-time\",\"enabled\":\"yes\"}", false)]
    public void Toggle_contract_requires_a_boolean_choice(string json, bool valid) =>
        Assert.Equal(valid, DaggerfallUiAction.Parse(System.Text.Encoding.UTF8.GetBytes(json)) is not null);

    private sealed class Fixture : IDisposable
    {
        internal readonly SpatialFake Spatial;
        internal readonly AppearanceFake Appearance;
        internal readonly EngineContextFake Engine;
        internal readonly DaggerfallSession Session;
        private ulong _step = 1;
        internal Fixture()
        {
            var inputs = ReadInputs(TestData.RepositoryRoot);
            List<string> releases = [];
            ContentFake content = new(releases); PopulateContent(content, inputs);
            Spatial = SpatialFake.Create(releases);
            Appearance = new(releases);
            Engine = EngineContextFake.Create(content, Spatial.Service, Appearance);
            Session = DaggerfallSession.StartNew(Engine.Context, new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults));
        }
        internal void Observe(params ProductInputEvent[] input) => Session.Update(new ProductUpdate(
            new ProductUpdateFacts(ProductLifecycleState.Running, 1, 1, 1, _step, 60, 0, 0, 1d / 60d,
                true, Engine.GameplayTime.Read().Rate, 0, .02), input));
        internal void Step(ulong? at = null)
        {
            if (at is { } value) _step = value;
            Session.Update(new ProductUpdate(OuterUpdate(_step++), []));
        }
        public void Dispose() => Session.Dispose();
    }
}
