using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Input;

namespace WorldRpg.Kit.Controls;

/// <summary>The ruleset's four actions that walk the player over the ground.</summary>
public sealed record MovementActions(InputAction Forward, InputAction Backward, InputAction Left, InputAction Right);

/// <summary>
/// What the player asks for, between the Engine's controls and the admitted steps. <see cref="Consume"/> takes in every
/// update's input once; <see cref="Observe"/> turns the view and keeps the presses of an update in play until a step
/// takes them (<see cref="ApplyObserved"/>), so that a press made while no step is due is not lost.
/// </summary>
/// <param name="controls">The Engine's sticks, look and actions. Walking is among the actions, so it has no keys of its own there.</param>
public sealed class PlayerInputSystem(FpsInput controls, MovementActions movement)
{
    private readonly HashSet<InputAction> _pendingActions = [];
    private FpsInputFrame _frame;

    /// <summary>The player's keys and buttons, as they are now.</summary>
    public PlayerControls Controls => controls.Controls;

    /// <summary>Input went away in this update, as when the window loses the keyboard.</summary>
    public bool Cleared { get; private set; }

    public Vector2 ObservedPlanarIntent { get; private set; }
    public bool HasPendingActions => _pendingActions.Count != 0;

    /// <summary>Takes in an update's input, once in each update, in play or not.</summary>
    /// <param name="lookSeconds">The update's own real seconds: a stick turns the view at its rate while the world holds still.</param>
    public void Consume(ReadOnlySpan<ProductInputEvent> inputs, float lookSeconds)
    {
        Cleared = false;
        foreach (ProductInputEvent input in inputs) Cleared |= input.Kind == InputEventKind.Clear;
        _frame = controls.Consume(inputs, lookSeconds);
    }

    /// <summary>
    /// What became of an action in this update, in order. Input that went away is <see cref="ActionEdge.Dropped"/> for
    /// every action, held or not, since a press may still wait for a step.
    /// </summary>
    public IEnumerable<ActionEdge> Edges(InputAction action)
    {
        List<ActionEdge> edges = Cleared ? [ActionEdge.Dropped] : [];
        foreach (ActionEvent happened in Controls.Happened)
            if (happened.Action == action) edges.Add(happened.Edge);
        return edges;
    }

    /// <summary>Turns the view by the update's look and keeps its movement and presses for the steps.</summary>
    public void Observe(PlayerControlState player, ReadOnlySpan<ProductInputEvent> inputs)
    {
        ArgumentNullException.ThrowIfNull(player);
        player.ValidateForInput();
        // Each sample is bounded by itself, so a flick that arrives as several turns as far as they do together.
        LookState look = new(player.YawRadians, player.PitchRadians);
        foreach (ProductInputEvent input in inputs)
            if (input.Kind == InputEventKind.PointerDelta)
                look = controls.IntegrateLook(look, new FpsInputFrame { PointerDelta = new Vector2(input.X, input.Y) }).After;
        look = controls.IntegrateLook(look, new FpsInputFrame { ControllerLookRadians = _frame.ControllerLookRadians }).After;
        (player.YawRadians, player.PitchRadians) = (look.YawRadians, look.PitchRadians);

        // Each axis is full by itself, so a mount is urged on as hard while it is reined to a side.
        ObservedPlanarIntent = Vector2.Clamp(Digital() + _frame.Movement, -Vector2.One, Vector2.One);
        if (Cleared) _pendingActions.Clear();
        foreach (ActionEvent happened in Controls.Happened)
            if (happened.Edge == ActionEdge.Pressed) _pendingActions.Add(happened.Action);
    }

    public void ClearPendingActions() => _pendingActions.Clear();
    public bool TakeAction(InputAction action) => _pendingActions.Remove(action);
    public void Request(InputAction action) => _pendingActions.Add(action);

    /// <summary>Hands a step the observed movement, and the presses to the first step alone.</summary>
    public void ApplyObserved(ProductUpdateState update, ActorControlRestrictions restrictions = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        update.PlanarIntent = restrictions.Movement ? Vector2.Zero : ObservedPlanarIntent;
        foreach (InputAction action in _pendingActions) update.Request(action);
        _pendingActions.Clear();
    }

    /// <summary>
    /// Lets go of every key and stick and forgets the presses that wait.
    /// </summary>
    /// <remarks>A mode change cannot wait for a release that never comes: a paused key or stick must not move the player when play resumes.</remarks>
    public void Neutralize()
    {
        Controls.DropAll();
        controls.Physical.Clear();
        _frame = default;
        _pendingActions.Clear();
        ObservedPlanarIntent = Vector2.Zero;
    }

    /// <summary>Turns by requested angles through Engine look limits, without advancing gameplay.</summary>
    public LookReceipt InspectLook(PlayerControlState player, double yawDegrees, double pitchDegrees)
    {
        // The request is already angular: sensitivity/inversion apply to devices, not these degrees.
        LookConfig config = controls.Config.PointerLookConfig with
        {
            HorizontalRadiansPerUnit = 1f, VerticalRadiansPerUnit = 1f,
            InvertHorizontal = false, InvertVertical = false, MaximumDeltaRadians = MathF.Tau,
        };
        LookReceipt receipt = Look.IntegrateClamped(new(new(player.YawRadians, player.PitchRadians),
            new Vector2((float)(yawDegrees * Math.PI / 180), (float)(pitchDegrees * Math.PI / 180)), config));
        player.YawRadians = receipt.After.YawRadians;
        player.PitchRadians = receipt.After.PitchRadians;
        return receipt;
    }

    /// <summary>Resolves the current view basis from committed product look state without changing it.</summary>
    public LookReceipt ResolveCurrentLook(PlayerControlState player)
    {
        ArgumentNullException.ThrowIfNull(player);
        player.ValidateForInput();
        LookRequest request = new(new LookState(player.YawRadians, player.PitchRadians), Vector2.Zero, controls.Config.PointerLookConfig);
        LookDiagnostic diagnostic = Look.Diagnose(request);
        if (diagnostic != LookDiagnostic.Accepted) throw new InvalidOperationException($"Look request rejected: {diagnostic}.");
        return Look.Integrate(request);
    }

    private Vector2 Digital() => new(Axis(movement.Right, movement.Left), Axis(movement.Forward, movement.Backward));

    private float Axis(InputAction positive, InputAction negative) => (Controls.Held(positive) ? 1f : 0f) - (Controls.Held(negative) ? 1f : 0f);
}

public sealed class ProductUpdateState(float deltaSeconds)
{
    public float DeltaSeconds { get; } = deltaSeconds;
    public Vector2 PlanarIntent
    {
        get => _planarIntent;
        set
        {
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y)) throw new ArgumentOutOfRangeException(nameof(value));
            _planarIntent = value;
        }
    }
    public void Request(InputAction action) => _actions.Add(action);
    public bool IsRequested(InputAction action) => _actions.Contains(action);
    public IReadOnlyCollection<InputAction> RequestedActions => _actions;

    private Vector2 _planarIntent;
    private readonly HashSet<InputAction> _actions = [];
}
