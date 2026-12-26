using Rusty.Engine;
using Rusty.Engine.Input;
using WorldRpg.Kit.Controls;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The player's actions, with the keys and buttons each starts with; the options menu shows them in this order and lets
/// the player change them. Help pages and the DOM name an action by its <see cref="InputAction.Name"/>.
/// </summary>
internal static class DaggerfallInput
{
    private const string MovementGroup = "Movement", CombatGroup = "Combat and use", MagicGroup = "Magic", InterfaceGroup = "Interface",
        MapsGroup = "Maps", TravelGroup = "Travel", RestGroup = "Rest", SavesGroup = "Saved games";

    internal static readonly InputAction Forward = new("move.forward", "Move forward", KeyboardControl.KeyW) { Group = MovementGroup };
    internal static readonly InputAction Backward = new("move.backward", "Move backward", KeyboardControl.KeyS) { Group = MovementGroup };
    internal static readonly InputAction Left = new("move.left", "Strafe left", KeyboardControl.KeyA) { Group = MovementGroup };
    internal static readonly InputAction Right = new("move.right", "Strafe right", KeyboardControl.KeyD) { Group = MovementGroup };
    internal static readonly InputAction Run = new("run", "Run", KeyboardControl.ShiftLeft) { Group = MovementGroup };
    internal static readonly InputAction Crouch = new("crouch", "Crouch", KeyboardControl.ControlLeft) { Group = MovementGroup };
    internal static readonly InputAction Jump = new("jump", "Jump", KeyboardControl.Space) { Group = MovementGroup };

    internal static readonly InputAction Attack = new("attack", "Attack", PointerButton.Primary, ControllerButton.Button0) { Group = CombatGroup };
    internal static readonly InputAction Block = new("block", "Guard", PointerButton.Secondary, ControllerButton.Button4) { Group = CombatGroup };
    internal static readonly InputAction Kick = new("kick", "Kick", KeyboardControl.KeyG, ControllerButton.Button5) { Group = CombatGroup };
    internal static readonly InputAction Interact = new("interact", "Use (crouched: pick a lock or a pocket)", KeyboardControl.KeyF, ControllerButton.Button1) { Group = CombatGroup };
    internal static readonly InputAction Carry = new("carry", "Carry an item (hold; attack throws it)", KeyboardControl.KeyH, ControllerButton.Button7) { Group = CombatGroup };
    internal static readonly InputAction ToggleWeapon = new("toggle-weapon", "Ready or sheathe weapon", KeyboardControl.KeyZ, ControllerButton.Button2) { Group = CombatGroup };

    internal static readonly InputAction Spell = new("spell", "Spellbook", KeyboardControl.KeyP) { Group = MagicGroup };
    internal static readonly InputAction UseMagicItem = new("use-magic-item", "Use magic item", KeyboardControl.KeyU) { Group = MagicGroup };
    internal static readonly InputAction Recast = new("recast", "Cast ready or last spell", KeyboardControl.KeyQ) { Group = MagicGroup };
    internal static readonly InputAction AbortSpell = new("abort-spell", "Abort spell", KeyboardControl.KeyE) { Group = MagicGroup };

    internal static readonly InputAction Inventory = new("inventory", "Inventory", KeyboardControl.KeyI, ControllerButton.Button8) { Group = InterfaceGroup };
    internal static readonly InputAction Character = new("character", "Character sheet", KeyboardControl.KeyC) { Group = InterfaceGroup };
    internal static readonly InputAction Menu = new("menu", "Game menu", KeyboardControl.Escape, ControllerButton.Button9)
        { Group = InterfaceGroup, FixedBecause = "These always open the game menu, so it is never lost." };
    internal static readonly InputAction Radial = new("radial", "Command radial", KeyboardControl.KeyX, ControllerButton.Button3) { Group = InterfaceGroup };
    internal static readonly InputAction Logbook = new("logbook", "Logbook", KeyboardControl.KeyL) { Group = InterfaceGroup };
    internal static readonly InputAction Notebook = new("notebook", "Notebook", KeyboardControl.KeyN) { Group = InterfaceGroup };

    internal static readonly InputAction Map = new("map", "Map", KeyboardControl.KeyM) { Group = MapsGroup };
    internal static readonly InputAction TravelMap = new("travel-map", "Travel map", KeyboardControl.KeyV) { Group = MapsGroup };
    internal static readonly InputAction Transport = new("transport", "Travel and transport", KeyboardControl.KeyT) { Group = TravelGroup };
    internal static readonly InputAction Rest = new("rest", "Rest", KeyboardControl.KeyR) { Group = RestGroup };
    internal static readonly InputAction QuickSave = new("quick-save", "Quick save", KeyboardControl.Digit9) { Group = SavesGroup };
    internal static readonly InputAction QuickLoad = new("quick-load", "Quick load", KeyboardControl.Digit0) { Group = SavesGroup };

    /// <summary>Every action, in the menu's order.</summary>
    internal static readonly IReadOnlyList<InputAction> All =
    [
        Forward, Backward, Left, Right, Run, Crouch, Jump,
        Attack, Block, Kick, Interact, Carry, ToggleWeapon,
        Spell, UseMagicItem, Recast, AbortSpell,
        Inventory, Character, Menu, Radial, Logbook, Notebook,
        Map, TravelMap, Transport, Rest, QuickSave, QuickLoad,
    ];

    internal static readonly MovementActions Movement = new(Forward, Backward, Left, Right);

    /// <summary>The actions that ask for a panel, a save or a spell and need no step of the world.</summary>
    internal static readonly IReadOnlyList<InputAction> Shortcuts =
        [Spell, Rest, Transport, QuickSave, QuickLoad, Logbook, Notebook, TravelMap, UseMagicItem, Recast, AbortSpell, Radial];

    /// <summary>The acts a press can make in the world, by the name a refusal gives them.</summary>
    internal static readonly IReadOnlyList<(InputAction Action, string Name)> WorldActs =
        [(Attack, "Attack"), (Kick, "Kick"), (Block, "Block"), (Interact, "Use"), (ToggleWeapon, "Weapon toggle"), (Recast, "Cast")];

    /// <summary>The refusal name of the world act an action (<c>attack</c>, <c>recast</c>) makes, or null for another one.</summary>
    internal static string? WorldAct(string action) =>
        WorldActs.Where(act => act.Action.Name == action).Select(act => act.Name).FirstOrDefault();

    /// <summary>The world acts this update presses: a key or button going down, or a request it carries (a DOM action that asked for one).</summary>
    internal static IEnumerable<string> PressedActs(PlayerInputSystem input, IReadOnlyCollection<InputAction> requested) =>
        WorldActs.Where(act => requested.Contains(act.Action) || input.Controls.Pressed(act.Action)).Select(act => act.Name).ToArray();

    /// <summary>
    /// The default look: sensitivity, pitch limits and inversion. Screen-space mouse Y increases downward and
    /// Engine camera pitch increases upward, so the vertical axis is inverted unless the player chooses otherwise.
    /// </summary>
    internal static readonly PlayerControlTuning Look =
        new(.0035f, -1.5533f, 1.5533f, .35f, InvertHorizontal: false, InvertVertical: true, WrapYaw: true);

    /// <summary>The default sticks.</summary>
    internal static readonly ControllerInputTuning Sticks = new(Deadzone: .2f, LookYawRadiansPerSecond: 2.5f, LookPitchRadiansPerSecond: 1.75f);

    /// <summary>
    /// The Engine's controls over these actions: the player's keys, look speeds and camera motion, all theirs to change in
    /// the options menu. Walking is declared above, in the game's own words, so the Engine's walking keys are left out.
    /// </summary>
    internal static FpsInput Create(IEngineContext engine, PlayerControlTuning look, ControllerInputTuning sticks)
    {
        RadialDeadzone deadzone = RadialDeadzone.Standard with { InnerRadius = sticks.Deadzone };
        FpsInputBindings bindings = FpsInputBindings.Standard with
        {
            ForwardKey = KeyboardControl.None, BackwardKey = KeyboardControl.None, LeftKey = KeyboardControl.None, RightKey = KeyboardControl.None,
            JumpKey = KeyboardControl.None, CrouchKey = KeyboardControl.None, SprintKey = KeyboardControl.None, UseKey = KeyboardControl.None,
            JumpButton = ControllerButton.None, CrouchButton = ControllerButton.None, SprintButton = ControllerButton.None, UseButton = ControllerButton.None,
        };
        return new FpsInput(engine, new FpsInputConfig(bindings, deadzone, deadzone,
            new LookConfig(look.LookSensitivity, look.LookSensitivity, look.PitchMinimumRadians, look.PitchMaximumRadians,
                look.MaximumLookDeltaRadians, look.InvertHorizontal, look.InvertVertical, look.WrapYaw),
            sticks.LookYawRadiansPerSecond, sticks.LookPitchRadiansPerSecond, InvertControllerHorizontal: false, InvertControllerVertical: true)
        {
            MovesCamera = true,
        }, [.. All]);
    }
}
