using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Input;
using WorldRpg.Kit.Controls;
using WorldRpg.Tests.Shared;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>What <see cref="PlayerInputSystem"/> adds to the Engine's controls: walking keys that are actions, and presses kept for a step.</summary>
public sealed class PlayerInputSystemTests
{
    private const float LookRate = .0035f, PadYaw = 2.5f, PadPitch = 1.75f;
    private static readonly InputAction Forward = new("go.forward", "Forward", KeyboardControl.KeyW), Backward = new("go.backward", "Backward", KeyboardControl.KeyS),
        Left = new("go.left", "Left", KeyboardControl.KeyA), Right = new("go.right", "Right", KeyboardControl.KeyD),
        Attack = new("attack", "Attack", PointerButton.Primary, ControllerButton.Button0);

    private readonly PlayerOptionsFake _options = new();
    private readonly PlayerControlState _player = new(new WorldPoint(0, 0, 0), 0, 0);
    private readonly PlayerInputSystem _input;

    public PlayerInputSystemTests()
    {
        FpsInputBindings bindings = FpsInputBindings.Standard with
        {
            ForwardKey = KeyboardControl.None, BackwardKey = KeyboardControl.None, LeftKey = KeyboardControl.None, RightKey = KeyboardControl.None,
            JumpKey = KeyboardControl.None, CrouchKey = KeyboardControl.None, SprintKey = KeyboardControl.None, UseKey = KeyboardControl.None,
            JumpButton = ControllerButton.None, CrouchButton = ControllerButton.None, SprintButton = ControllerButton.None, UseButton = ControllerButton.None,
        };
        RadialDeadzone deadzone = RadialDeadzone.Standard with { InnerRadius = .2f };
        _input = new(new FpsInput(_options.Alone(), new FpsInputConfig(bindings, deadzone, deadzone,
            new LookConfig(LookRate, LookRate, -1.5533f, 1.5533f, .35f, false, true, true), PadYaw, PadPitch, false, true),
            [Forward, Backward, Left, Right, Attack]), new MovementActions(Forward, Backward, Left, Right));
    }

    [Theory]
    [InlineData(KeyboardControl.KeyW, 0f, 1f)]
    [InlineData(KeyboardControl.KeyS, 0f, -1f)]
    [InlineData(KeyboardControl.KeyA, -1f, 0f)]
    [InlineData(KeyboardControl.KeyD, 1f, 0f)]
    public void Each_walking_action_moves_its_own_way(KeyboardControl key, float x, float y) =>
        Assert.Equal(new Vector2(x, y), Step(Key(key, InputEdge.Pressed)).PlanarIntent);

    [Fact]
    public void Walking_keys_add_up_last_until_released_and_end_with_a_clear()
    {
        Assert.Equal(new Vector2(1, 1), Step(Key(KeyboardControl.KeyW, InputEdge.Pressed), Key(KeyboardControl.KeyD, InputEdge.Pressed)).PlanarIntent);
        Assert.Equal(new Vector2(1, 0), Step(Key(KeyboardControl.KeyS, InputEdge.Pressed)).PlanarIntent);
        Assert.Equal(new Vector2(1, -1), Step(Key(KeyboardControl.KeyW, InputEdge.Released)).PlanarIntent);
        Assert.Equal(new Vector2(1, -1), Step().PlanarIntent);
        Assert.Equal(Vector2.Zero, Step(Clear()).PlanarIntent);
        Assert.Equal(Vector2.Zero, Step().PlanarIntent);
    }

    [Fact]
    public void A_key_the_player_moved_walks_and_the_old_one_no_longer_does()
    {
        _options.Bind("go.forward", KeyboardControl.KeyB);
        Assert.Equal(Vector2.Zero, Step(Key(KeyboardControl.KeyW, InputEdge.Pressed)).PlanarIntent);
        Assert.Equal(Vector2.UnitY, Step(Key(KeyboardControl.KeyB, InputEdge.Pressed)).PlanarIntent);
    }

    [Fact]
    public void Keys_and_stick_ask_for_the_same_walk_and_never_more_than_full()
    {
        Assert.Equal(Vector2.UnitY, Step(Axis(ControllerAxis.Axis1, -1)).PlanarIntent);
        Assert.Equal(Vector2.UnitY, Step(Key(KeyboardControl.KeyW, InputEdge.Pressed)).PlanarIntent);
        Assert.Equal(Vector2.UnitY, Step(Axis(ControllerAxis.Axis1, 0)).PlanarIntent);
    }

    [Theory]
    [InlineData(.2f, 0f)]
    [InlineData(.6f, .5f)]
    [InlineData(-1f, -1f)]
    public void Past_its_dead_zone_a_stick_counts_from_nothing(float deflection, float expected) =>
        Assert.Equal(expected, Step(Axis(ControllerAxis.Axis0, deflection)).PlanarIntent.X, 5);

    [Fact]
    public void A_stick_turns_the_view_at_its_rate_over_the_updates_own_time_and_stops_at_the_pitch_limit()
    {
        Observe(.1f, Axis(ControllerAxis.Axis2, 1));
        Assert.Equal(PadYaw * .1f, _player.YawRadians, 5);
        Observe(.1f, Axis(ControllerAxis.Axis2, 0), Axis(ControllerAxis.Axis3, 1));
        Assert.Equal(PadYaw * .1f, _player.YawRadians, 5);
        Assert.Equal(-PadPitch * .1f, _player.PitchRadians, 5);
        for (int update = 0; update < 100; update++) Observe(.1f);
        Assert.Equal(-1.5533f, _player.PitchRadians, 4);
    }

    [Fact]
    public void The_mouse_turns_by_the_players_speed_and_each_sample_is_bounded_by_itself()
    {
        _options.Look = _options.Look with { MouseSpeed = 2, MouseInverted = true };
        Step(Pointer(10, 10));
        Assert.Equal(20 * LookRate, _player.YawRadians, 5);
        Assert.Equal(20 * LookRate, _player.PitchRadians, 5);
        // A fast flick turns by the bound, and its update still walks and acts.
        ProductUpdateState flick = Step(Key(KeyboardControl.KeyW, InputEdge.Pressed), Button(InputEdge.Pressed), Pointer(500, 0), Pointer(500, 0));
        Assert.Equal(20 * LookRate + 2 * .35f, _player.YawRadians, 4);
        Assert.Equal(Vector2.UnitY, flick.PlanarIntent);
        Assert.True(flick.IsRequested(Attack));
    }

    [Fact]
    public void A_press_waits_for_a_step_and_only_the_first_step_gets_it()
    {
        Observe(.02f, Button(InputEdge.Pressed), Button(InputEdge.Released));
        Assert.True(_input.HasPendingActions);
        Observe(.02f);
        Assert.Contains(Attack, Apply().RequestedActions);
        Assert.Empty(Apply().RequestedActions);
    }

    [Fact]
    public void A_held_button_presses_once_and_a_release_rearms_it()
    {
        Assert.True(Step(Pad(InputEdge.Pressed)).IsRequested(Attack));
        Assert.False(Step(Pad(InputEdge.Held)).IsRequested(Attack));
        Assert.False(Step(Pad(InputEdge.Released)).IsRequested(Attack));
        Assert.True(Step(Pad(InputEdge.Pressed)).IsRequested(Attack));
    }

    [Fact]
    public void A_clear_drops_what_was_pressed_before_it_even_when_nothing_is_held()
    {
        Observe(0, Button(InputEdge.Pressed), Button(InputEdge.Released));
        Observe(0, Clear());
        Assert.True(_input.Cleared);
        Assert.Equal([ActionEdge.Dropped], _input.Edges(Attack));
        Assert.Empty(Apply().RequestedActions);
        Observe(0, Clear(), Button(InputEdge.Pressed));
        Assert.Equal([ActionEdge.Dropped, ActionEdge.Pressed], _input.Edges(Attack));
        Assert.True(Apply().IsRequested(Attack));
    }

    [Fact]
    public void Neutralize_drops_keys_sticks_and_presses_a_mode_change_would_carry()
    {
        Observe(0, Key(KeyboardControl.KeyW, InputEdge.Pressed), Axis(ControllerAxis.Axis0, 1), Button(InputEdge.Pressed));
        _input.Neutralize();
        Assert.False(_input.HasPendingActions);
        Assert.Equal(Vector2.Zero, Step().PlanarIntent);
    }

    [Fact]
    public void Restrictions_mask_walking_without_losing_look_or_held_keys_and_release_vertical_drive()
    {
        ActorControlRestrictions restrictions = new(Movement: true, PhysicalAttacks: true);
        Observe(0, Key(KeyboardControl.KeyW, InputEdge.Pressed), Pointer(20, 0));
        ProductUpdateState blocked = new(1);
        _input.ApplyObserved(blocked, restrictions);
        Assert.Equal(Vector2.Zero, blocked.PlanarIntent);
        Assert.NotEqual(0, _player.YawRadians);
        Assert.Equal(Vector2.UnitY, Step().PlanarIntent);
        var controls = restrictions.Restrict(new(JumpPressed: true, JumpHeld: true, CrouchRequested: true, VerticalVelocity: 3f));
        Assert.Equal(Vector2.Zero, controls.PlanarIntent);
        Assert.Null(controls.VerticalVelocity);
        Assert.False(controls.JumpPressed);
        Assert.False(controls.JumpHeld);
        Assert.True(controls.CrouchRequested);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Nonfinite_tuning_or_intent_is_refused(float invalid)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerControlTuning(invalid, -.5f, .5f, 1f, false, false, true).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ControllerInputTuning(.2f, invalid, 1f).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new CharacterControllerTuning(Radius: invalid).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProductUpdateState(1f).PlanarIntent = new Vector2(invalid, 0));
    }

    private void Observe(float seconds, params ProductInputEvent[] inputs)
    {
        _input.Consume(inputs, seconds);
        _input.Observe(_player, inputs);
    }

    private ProductUpdateState Apply()
    {
        ProductUpdateState update = new(1f / 60f);
        _input.ApplyObserved(update);
        return update;
    }

    private ProductUpdateState Step(params ProductInputEvent[] inputs)
    {
        Observe(1f / 60f, inputs);
        return Apply();
    }

    private static ProductInputEvent Key(KeyboardControl key, InputEdge edge) => new() { Kind = InputEventKind.Key, Keyboard = key, Edge = edge };
    private static ProductInputEvent Button(InputEdge edge) => new() { Kind = InputEventKind.PointerButton, PointerButton = PointerButton.Primary, Edge = edge };
    private static ProductInputEvent Pad(InputEdge edge) => new() { Kind = InputEventKind.ControllerButton, ControllerButton = ControllerButton.Button0, Edge = edge };
    private static ProductInputEvent Axis(ControllerAxis axis, float value) => new() { Kind = InputEventKind.ControllerAxis, ControllerAxis = axis, X = value };
    private static ProductInputEvent Pointer(float x, float y) => new() { Kind = InputEventKind.PointerDelta, X = x, Y = y };
    private static ProductInputEvent Clear() => new() { Kind = InputEventKind.Clear };
}
