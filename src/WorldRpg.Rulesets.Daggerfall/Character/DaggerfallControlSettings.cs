using Rusty.Engine;
using System.Text;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>One semantic control action: its id, default controls and what it drives.</summary>
/// <param name="Id">The action id the session dispatches.</param>
/// <param name="DefaultKeys">The default physical controls.</param>
/// <param name="Category">Movement, combat, interface, magic, rest, maps or transport.</param>
public sealed record DaggerfallControlAction(string Id, IReadOnlyList<string> DefaultKeys, string Category);

/// <summary>
/// Semantic controls: the rebindable action catalog with conflict, reserved-key and reset policy.
/// Movement, use, inventory, spell, rest, map and transport actions rebind through this
/// owner; player preference lives here while authored ruleset tuning stays in DaggerfallTuning.
/// A rebinding that collides with another gameplay action is refused naming the holder, unless
/// the caller swaps them explicitly. Escape is reserved for the menu and never rebinds. Text
/// entry consumes keys before gameplay: while a text field holds focus no rebinding fires a
/// gameplay action, so typing never attacks.
/// </summary>
public sealed class DaggerfallControlSettings
{
    /// <summary>The key no action other than the fixed menu may claim.</summary>
    public const string ReservedKey = "Escape";

    /// <summary>The semantic action catalog with defaults and categories.</summary>
    public static readonly IReadOnlyList<DaggerfallControlAction> Catalog =
    [
        new("move.forward", ["KeyW"], "movement"),
        new("move.backward", ["KeyS"], "movement"),
        new("move.left", ["KeyA"], "movement"),
        new("move.right", ["KeyD"], "movement"),
        new("run", ["ShiftLeft"], "movement"),
        new("crouch", ["ControlLeft"], "movement"),
        new("jump", ["Space"], "movement"),
        new("attack", ["Primary"], "combat"),
        new("block", ["Secondary"], "combat"),
        new("kick", ["KeyG"], "combat"),
        new("interact", ["KeyF"], "combat"),
        new("carry", ["KeyH"], "combat"),
        new("toggle-weapon", ["KeyZ"], "combat"),
        new("inventory", ["KeyI"], "interface"),
        new("character", ["KeyC"], "interface"),
        new("menu", [ReservedKey], "interface"),
        new("radial", ["KeyX"], "interface"),
        new("spell", ["KeyP"], "magic"),
        new("rest", ["KeyR"], "rest"),
        new("map", ["KeyM"], "maps"),
        new("transport", ["KeyT"], "transport"),
        new("quick-save", ["Digit9"], "saves"),
        new("quick-load", ["Digit0"], "saves"),
        new("logbook", ["KeyL"], "interface"),
        new("notebook", ["KeyN"], "interface"),
        new("travel-map", ["KeyV"], "maps"),
        new("use-magic-item", ["KeyU"], "magic"),
        new("recast", ["KeyQ"], "magic"),
        new("abort-spell", ["KeyE"], "magic"),
    ];

    /// <summary>What the controls screen calls each action, in the player's words.</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["move.forward"] = "Move forward", ["move.backward"] = "Move backward", ["move.left"] = "Strafe left", ["move.right"] = "Strafe right",
        ["run"] = "Run", ["crouch"] = "Crouch", ["jump"] = "Jump", ["attack"] = "Attack", ["block"] = "Guard", ["kick"] = "Kick", ["interact"] = "Use (crouched: pick a lock or a pocket)",
        ["carry"] = "Carry an item (hold; attack throws it)",
        ["toggle-weapon"] = "Ready or sheathe weapon", ["inventory"] = "Inventory", ["character"] = "Character sheet", ["menu"] = "Game menu", ["radial"] = "Command radial",
        ["spell"] = "Spellbook", ["rest"] = "Rest", ["map"] = "Map", ["transport"] = "Travel and transport",
        ["quick-save"] = "Quick save", ["quick-load"] = "Quick load", ["logbook"] = "Logbook", ["notebook"] = "Notebook",
        ["travel-map"] = "Travel map", ["use-magic-item"] = "Use magic item", ["recast"] = "Cast ready or last spell", ["abort-spell"] = "Abort spell",
    };

    /// <summary>The categories in the order the controls screen groups them, with their headings.</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Categories =
    [
        ("movement", "Movement"), ("combat", "Combat and use"), ("magic", "Magic"),
        ("interface", "Interface"), ("maps", "Maps"), ("transport", "Travel"), ("rest", "Rest"), ("saves", "Saved games"),
    ];

    /// <summary>Why a binding cannot be changed, or null when it can.</summary>
    public static string? FixedReason(string action) => action == MenuAction ? "Escape always opens the game menu, so it is never lost." : null;

    /// <summary>Why an action takes no controller button, or null when it can.</summary>
    public static string? ButtonFixedReason(string action) =>
        action == MenuAction ? "The menu keeps its own controller button."
        : IsDirection(action) ? "Moving uses the left stick."
        : IsControllerBindable(action) ? null : "This action is on the keyboard only for now.";

    private const string MenuAction = "menu";
    private readonly Dictionary<string, List<string>> _bindings;

    /// <summary>The controller's buttons are numbered 0 to 15 in the standard layout the shell delivers.</summary>
    public const int ControllerButtonCount = 16;

    /// <summary>The Engine's positional buttons by number.</summary>
    private static readonly ControllerButton[] Buttons =
    [
        ControllerButton.Button0, ControllerButton.Button1, ControllerButton.Button2, ControllerButton.Button3,
        ControllerButton.Button4, ControllerButton.Button5, ControllerButton.Button6, ControllerButton.Button7,
        ControllerButton.Button8, ControllerButton.Button9, ControllerButton.Button10, ControllerButton.Button11,
        ControllerButton.Button12, ControllerButton.Button13, ControllerButton.Button14, ControllerButton.Button15,
    ];

    private static int Number(ControllerButton button) => Array.IndexOf(Buttons, button);

    /// <summary>
    /// The player's controller bindings, action to button numbers, or null for the authored pad layout.
    /// The four directions ride the stick and the menu keeps its authored button, so neither is in the map.
    /// </summary>
    private Dictionary<string, List<int>>? _controller;

    /// <summary>The semantic input action a catalog action raises; the pad binds these.</summary>
    public static InputActionId InputAction(string action) => new("daggerfall." + action);

    /// <summary>
    /// Whether a catalog action can be put on a controller button: the actions the input system raises, but not the
    /// menu, which keeps its button. Moving rides the left stick, and running, crouching and jumping are read
    /// from their keys by locomotion, so a button for them would do nothing.
    /// </summary>
    public static bool IsControllerBindable(string action) => action != MenuAction && Raised.Contains(InputAction(action));

    private static readonly HashSet<InputActionId> Raised = [.. DaggerfallInput.Bindings.Select(binding => binding.Action)];

    // Whether an action reads how long its binding stays down. A mapping fires on its one edge, so these map the
    // release as well as the press.
    private static bool ReadsRelease(string action) => action is "attack" or "block" or "carry";

    private static bool IsDirection(string action) => action.StartsWith("move.", StringComparison.Ordinal);

    /// <summary>The pad bindings in force: the player's when they rebound any, otherwise the authored layout.</summary>
    public IReadOnlyList<ControllerActionBinding> ControllerActions(IReadOnlyList<ControllerActionBinding> authored)
    {
        ArgumentNullException.ThrowIfNull(authored);
        if (_controller is null) return authored;
        return [.. authored.Where(binding => binding.Action == InputAction(MenuAction)),
            .. _controller.SelectMany(entry => entry.Value.Select(button => new ControllerActionBinding(Buttons[button], InputAction(entry.Key))))];
    }

    /// <summary>The controller buttons each catalog action answers to under the given authored layout.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<int>> ControllerButtons(IReadOnlyList<ControllerActionBinding> authored)
    {
        ILookup<InputActionId, int> buttons = ControllerActions(authored).ToLookup(binding => binding.Action, binding => Number(binding.Button));
        return Catalog.ToDictionary(action => action.Id, action => (IReadOnlyList<int>)[.. buttons[InputAction(action.Id)].Order()], StringComparer.Ordinal);
    }

    /// <summary>
    /// Puts one action on one controller button: refuses the menu's button and a button another action holds,
    /// naming it, unless the caller swaps them, when that action takes the rebound action's old buttons.
    /// </summary>
    public void RebindButton(string action, int button, IReadOnlyList<ControllerActionBinding> authored, bool swap = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        if (!IsControllerBindable(action))
            throw new ArgumentOutOfRangeException(nameof(action), action, action == MenuAction
                ? "The menu always answers its own controller button and cannot be rebound."
                : ButtonFixedReason(action) ?? "This action takes no controller button.");
        if (button is < 0 or >= ControllerButtonCount)
            throw new ArgumentOutOfRangeException(nameof(button), button, $"Controller buttons are numbered 0 to {ControllerButtonCount - 1}.");
        if (authored.Any(binding => binding.Action == InputAction(MenuAction) && Number(binding.Button) == button))
            throw new InvalidOperationException("That button always opens the menu; choose another.");
        Dictionary<string, List<int>> map = Catalog.Where(candidate => IsControllerBindable(candidate.Id))
            .ToDictionary(candidate => candidate.Id, candidate => ControllerButtons(authored)[candidate.Id].ToList(), StringComparer.Ordinal);
        string? holder = map.FirstOrDefault(entry => entry.Key != action && entry.Value.Contains(button)).Key;
        if (holder is not null && !swap)
            throw new InvalidOperationException($"Controller button {button} already answers '{holder}'; swap them explicitly or choose another button.");
        if (holder is not null) map[holder] = [.. map[holder].Where(value => value != button), .. map[action]];
        map[action] = [button];
        _controller = map;
    }

    /// <summary>Creates default settings.</summary>
    public DaggerfallControlSettings() => _bindings = CreateDefaultBindings();

    /// <summary>Mouse sensitivity relative to the ruleset default.</summary>
    public float LookSensitivity { get; private set; } = 1f;
    /// <summary>Whether idle gameplay holds Engine time until the player moves or acts.</summary>
    public bool ActionDrivenTime { get; private set; }
    public void SetActionDrivenTime(bool enabled) => ActionDrivenTime = enabled;

    /// <summary>
    /// Whether revealing splat figures are drawn covered: each that states a modesty has its marked groups tinted to its
    /// skin, at once for those already drawn. A gameplay preference, persisted with the controls.
    /// </summary>
    public bool Modesty { get; private set; } = DefaultModesty;
    public const bool DefaultModesty = false;
    public void SetModesty(bool covered) => Modesty = covered;

    /// <summary>
    /// How much swings and blows move the drawn view, from 0 (not at all) to 1 in steps of <see cref="CameraMotionStep"/>.
    /// It never touches the aim. A comfort preference, persisted with the controls.
    /// </summary>
    public float CameraMotion { get; private set; } = 1;
    public const float CameraMotionStep = .25f;

    public void SetCameraMotion(float share)
    {
        if (!float.IsFinite(share) || share < 0 || share > 1 || MathF.Abs(share / CameraMotionStep - MathF.Round(share / CameraMotionStep)) > 1e-3f)
            throw new ArgumentOutOfRangeException(nameof(share), share, $"Camera motion is 0 to 1 in steps of {CameraMotionStep:0.##}.");
        CameraMotion = MathF.Round(share / CameraMotionStep) * CameraMotionStep;
    }

    /// <summary>Whether the vertical look device axis is inverted.</summary>
    public bool InvertVertical { get; private set; } = DaggerfallInput.Look.InvertVertical;

    /// <summary>The smallest UI scale a player may choose.</summary>
    public const float MinimumUiScale = 0.5f;
    /// <summary>The largest UI scale a player may choose.</summary>
    public const float MaximumUiScale = 3f;
    /// <summary>The step a chosen UI scale moves in.</summary>
    public const float UiScaleStep = 0.25f;

    /// <summary>
    /// The player's chosen UI scale, or null to follow the window: the DOM then picks the largest
    /// step that fits its reference layout. A presentation preference, persisted with the controls.
    /// </summary>
    public float? UiScale { get; private set; }

    /// <summary>Chooses a UI scale, or null for automatic; a value off the steps or out of range is refused.</summary>
    public void SetUiScale(float? scale)
    {
        if (scale is float value
            && (!float.IsFinite(value) || value < MinimumUiScale || value > MaximumUiScale
                || MathF.Abs(value / UiScaleStep - MathF.Round(value / UiScaleStep)) > 1e-4f))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale,
                $"The interface scale is {MinimumUiScale:0.##} to {MaximumUiScale:0.##} in steps of {UiScaleStep:0.##}.");
        }

        UiScale = scale;
    }

    /// <summary>Whether refreshed ground cover (grass, relief and tufts) grows near the player: a video preference.</summary>
    public bool GroundCover { get; private set; } = true;
    public void SetGroundCover(bool grows) => GroundCover = grows;

    /// <summary>How far ground cover reaches, as a share of its tuned reach, in steps of <see cref="ClutterDistanceStep"/>.</summary>
    public float ClutterDistance { get; private set; } = 1;
    public const float MinimumClutterDistance = .5f, MaximumClutterDistance = 2, ClutterDistanceStep = .1f;

    public void SetClutterDistance(float share)
    {
        if (!float.IsFinite(share) || share < MinimumClutterDistance - 1e-4f || share > MaximumClutterDistance + 1e-4f
            || MathF.Abs(share / ClutterDistanceStep - MathF.Round(share / ClutterDistanceStep)) > 1e-3f)
            throw new ArgumentOutOfRangeException(nameof(share), share,
                $"Clutter reaches {MinimumClutterDistance:0.#} to {MaximumClutterDistance:0.#} times its distance, in steps of {ClutterDistanceStep:0.#}.");
        ClutterDistance = MathF.Round(share / ClutterDistanceStep) * ClutterDistanceStep;
    }

    /// <summary>Which lamps cast shadows near the player, in what sectors, and whether outdoors too: a video preference.</summary>
    internal DaggerfallLampShadowChoice LampShadows { get; private set; } = DaggerfallLampShadowChoice.Default;
    internal void SetLampShadows(DaggerfallLampShadowChoice choice) => LampShadows = choice.Validate();

    /// <summary>
    /// Whether exterior building walls, doors and roofs project outward silhouette relief (<c>exterior-extrude.wgsl</c>, #11075).
    /// </summary>
    public bool ExteriorExtrude { get; private set; } = DefaultExteriorExtrude;
    public const bool DefaultExteriorExtrude = true;
    public void SetExteriorExtrude(bool enabled) => ExteriorExtrude = enabled;

    /// <summary>
    /// How deep a building's walls, doors and roofs draw their relief near the player, as a share of the depth each
    /// record's relief states, in steps of <see cref="SurfaceReliefStep"/>: a video preference. 0 draws them flat.
    /// </summary>
    public float SurfaceRelief { get; private set; } = DefaultSurfaceRelief;
    public const float DefaultSurfaceRelief = .6f, MaximumSurfaceRelief = 2, SurfaceReliefStep = .1f;

    public void SetSurfaceRelief(float strength)
    {
        if (!float.IsFinite(strength) || strength < -1e-4f || strength > MaximumSurfaceRelief + 1e-4f
            || MathF.Abs(strength / SurfaceReliefStep - MathF.Round(strength / SurfaceReliefStep)) > 1e-3f)
            throw new ArgumentOutOfRangeException(nameof(strength), strength,
                $"Surface relief is 0 to {MaximumSurfaceRelief:0.#} times its depth, in steps of {SurfaceReliefStep:0.#}.");
        SurfaceRelief = MathF.Round(strength / SurfaceReliefStep) * SurfaceReliefStep;
    }

    /// <summary>
    /// How far from the player building relief reaches before it has faded flat, as a share of its tuned fade
    /// (<see cref="DaggerfallSurfaceReliefTuning"/>), in steps of <see cref="ReliefDistanceStep"/>: a video preference.
    /// </summary>
    public float ReliefDistance { get; private set; } = 1;
    public const float MinimumReliefDistance = .5f, MaximumReliefDistance = 20, ReliefDistanceStep = .25f;

    public void SetReliefDistance(float share)
    {
        if (!float.IsFinite(share) || share < MinimumReliefDistance - 1e-4f || share > MaximumReliefDistance + 1e-4f
            || MathF.Abs(share / ReliefDistanceStep - MathF.Round(share / ReliefDistanceStep)) > 1e-3f)
            throw new ArgumentOutOfRangeException(nameof(share), share,
                $"Relief reaches {MinimumReliefDistance:0.#} to {MaximumReliefDistance:0.#} times its distance, in steps of {ReliefDistanceStep:0.##}.");
        ReliefDistance = MathF.Round(share / ReliefDistanceStep) * ReliefDistanceStep;
    }

    /// <summary>Whether interior and dungeon walls project outward silhouette relief (<c>interior-extrude.wgsl</c>, #11043, #11067).</summary>
    public bool InteriorExtrude { get; private set; } = DefaultInteriorExtrude;
    public const bool DefaultInteriorExtrude = true;
    public void SetInteriorExtrude(bool enabled) => InteriorExtrude = enabled;

    /// <summary>Outward projection depth scale for interior silhouette relief, in steps of <see cref="InteriorExtrudeDepthStep"/>.</summary>
    public float InteriorExtrudeDepth { get; private set; } = DefaultInteriorExtrudeDepth;
    public const float DefaultInteriorExtrudeDepth = 1f, MinimumInteriorExtrudeDepth = .2f, MaximumInteriorExtrudeDepth = 2f, InteriorExtrudeDepthStep = .1f;

    public void SetInteriorExtrudeDepth(float scale)
    {
        if (!float.IsFinite(scale) || scale < MinimumInteriorExtrudeDepth - 1e-4f || scale > MaximumInteriorExtrudeDepth + 1e-4f
            || MathF.Abs(scale / InteriorExtrudeDepthStep - MathF.Round(scale / InteriorExtrudeDepthStep)) > 1e-3f)
            throw new ArgumentOutOfRangeException(nameof(scale), scale,
                $"Outward relief depth is {MinimumInteriorExtrudeDepth:0.#} to {MaximumInteriorExtrudeDepth:0.#} times its height, in steps of {InteriorExtrudeDepthStep:0.#}.");
        InteriorExtrudeDepth = MathF.Round(scale / InteriorExtrudeDepthStep) * InteriorExtrudeDepthStep;
    }

    /// <summary>Height cutoff separating recessed mortar from projecting interior stonework, in steps of <see cref="InteriorExtrudeCutoffStep"/>.</summary>
    public float InteriorExtrudeCutoff { get; private set; } = DefaultInteriorExtrudeCutoff;
    public const float DefaultInteriorExtrudeCutoff = .35f, MinimumInteriorExtrudeCutoff = .1f, MaximumInteriorExtrudeCutoff = .7f, InteriorExtrudeCutoffStep = .05f;

    public void SetInteriorExtrudeCutoff(float cutoff)
    {
        if (!float.IsFinite(cutoff) || cutoff < MinimumInteriorExtrudeCutoff - 1e-4f || cutoff > MaximumInteriorExtrudeCutoff + 1e-4f
            || MathF.Abs(cutoff / InteriorExtrudeCutoffStep - MathF.Round(cutoff / InteriorExtrudeCutoffStep)) > 1e-3f)
            throw new ArgumentOutOfRangeException(nameof(cutoff), cutoff,
                $"Outward relief cutoff is {MinimumInteriorExtrudeCutoff:0.##} to {MaximumInteriorExtrudeCutoff:0.##}, in steps of {InteriorExtrudeCutoffStep:0.##}.");
        InteriorExtrudeCutoff = MathF.Round(cutoff / InteriorExtrudeCutoffStep) * InteriorExtrudeCutoffStep;
    }

    /// <summary>Distance reach multiplier for outward interior relief fade, in steps of <see cref="InteriorExtrudeDistanceStep"/>.</summary>
    public float InteriorExtrudeDistance { get; private set; } = DefaultInteriorExtrudeDistance;
    public const float DefaultInteriorExtrudeDistance = 1f, MinimumInteriorExtrudeDistance = .5f, MaximumInteriorExtrudeDistance = 3f, InteriorExtrudeDistanceStep = .25f;

    public void SetInteriorExtrudeDistance(float share)
    {
        if (!float.IsFinite(share) || share < MinimumInteriorExtrudeDistance - 1e-4f || share > MaximumInteriorExtrudeDistance + 1e-4f
            || MathF.Abs(share / InteriorExtrudeDistanceStep - MathF.Round(share / InteriorExtrudeDistanceStep)) > 1e-3f)
            throw new ArgumentOutOfRangeException(nameof(share), share,
                $"Outward relief distance is {MinimumInteriorExtrudeDistance:0.#} to {MaximumInteriorExtrudeDistance:0.#} times its reach, in steps of {InteriorExtrudeDistanceStep:0.##}.");
        InteriorExtrudeDistance = MathF.Round(share / InteriorExtrudeDistanceStep) * InteriorExtrudeDistanceStep;
    }

    internal DaggerfallInteriorExtrudeTuning InteriorExtrudeTuning =>
        new(InteriorExtrudeDepth, InteriorExtrudeCutoff, InteriorExtrudeDistance);

    /// <summary>The sound buses the player sets levels for, in the order the settings show them, with their names.</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> SoundBuses =
        [("music", "Music"), ("ambient", "Ambience"), ("effects", "Sound effects"), ("interface", "Interface sounds")];

    /// <summary>The step a sound level moves in; levels run from silent (0) to full (1).</summary>
    public const float VolumeStep = 0.05f;

    private Dictionary<string, float>? _volumes;

    /// <summary>The level of one sound bus, full unless the player lowered it.</summary>
    public float Volume(string bus)
    {
        if (!SoundBuses.Any(candidate => candidate.Id == bus)) throw new ArgumentOutOfRangeException(nameof(bus), bus, "No sound bus carries this id.");
        return _volumes?.GetValueOrDefault(bus, 1f) ?? 1f;
    }

    /// <summary>Sets one sound bus's level, from 0 (silent) to 1 (full) in steps of <see cref="VolumeStep"/>.</summary>
    public void SetVolume(string bus, float level)
    {
        _ = Volume(bus);
        if (!float.IsFinite(level) || level < 0 || level > 1 || MathF.Abs(level / VolumeStep - MathF.Round(level / VolumeStep)) > 1e-3f)
            throw new ArgumentOutOfRangeException(nameof(level), level, $"A sound level is 0 to 1 in steps of {VolumeStep:0.##}.");
        _volumes ??= new(StringComparer.Ordinal);
        _volumes[bus] = MathF.Round(level / VolumeStep) * VolumeStep;
    }

    /// <summary>Changes the player look preferences without changing authored tuning.</summary>
    public void SetLook(float sensitivity, bool invertVertical)
    {
        if (!float.IsFinite(sensitivity) || sensitivity <= 0) throw new ArgumentOutOfRangeException(nameof(sensitivity));
        LookSensitivity = sensitivity; InvertVertical = invertVertical;
    }

    private DaggerfallControlSettings(DaggerfallControlPreferences preferences)
    {
        _bindings = CopyBindings(preferences.Bindings);
        SetLook(preferences.LookSensitivity, preferences.InvertVertical);
        ActionDrivenTime = preferences.ActionDrivenTime;
        SetModesty(preferences.Modesty);
        SetCameraMotion(preferences.CameraMotion);
        SetUiScale(preferences.UiScale);
        GroundCover = preferences.GroundCover;
        SetClutterDistance(preferences.ClutterDistance);
        SetLampShadows(new(Enum.TryParse(preferences.LampShadows, ignoreCase: true, out DaggerfallLampShadowLamps lamps) ? lamps
            : throw new ArgumentOutOfRangeException(nameof(preferences), preferences.LampShadows, "No lamp shadow choice carries this name."),
            preferences.ShadowSectors, preferences.OutdoorLampShadows));
        SetExteriorExtrude(preferences.ExteriorExtrude);
        SetSurfaceRelief(preferences.SurfaceRelief);
        SetReliefDistance(preferences.ReliefDistance);
        SetInteriorExtrude(preferences.InteriorExtrude);
        SetInteriorExtrudeDepth(preferences.InteriorExtrudeDepth);
        SetInteriorExtrudeCutoff(preferences.InteriorExtrudeCutoff);
        SetInteriorExtrudeDistance(preferences.InteriorExtrudeDistance);
        _controller = preferences.Controller?.ToDictionary(entry => entry.Key, entry => entry.Value.ToList(), StringComparer.Ordinal);
        foreach ((string bus, float level) in preferences.Volumes ?? []) SetVolume(bus, level);
    }

    /// <summary>The controls one action answers to.</summary>
    public IReadOnlyList<string> KeysFor(string action) =>
        _bindings.TryGetValue(action, out List<string>? keys) ? keys : throw new ArgumentOutOfRangeException(nameof(action), action, "No semantic control action carries this id.");

    /// <summary>Every action with its controls.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> All => _bindings.ToDictionary(entry => entry.Key, entry => (IReadOnlyList<string>)entry.Value, StringComparer.Ordinal);

    /// <summary>
    /// Rebinds one action: refuses reserved controls and collisions, naming the holder. Pass swap
    /// to exchange the rebound action's old controls with one conflicting action.
    /// </summary>
    public void Rebind(string action, IReadOnlyList<string> keys, bool swap = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(keys);
        if (!_bindings.ContainsKey(action))
        {
            throw new ArgumentOutOfRangeException(nameof(action), action, "No semantic control action carries this id.");
        }

        if (string.Equals(action, MenuAction, StringComparison.Ordinal))
        {
            throw new ArgumentException("The menu always answers Escape and cannot be rebound.", nameof(action));
        }

        List<string> requested = ValidateActionKeys(action, keys, nameof(keys));
        if (_bindings[action].SequenceEqual(requested, StringComparer.Ordinal))
        {
            return;
        }

        string[] holders = _bindings
            .Where(entry => !string.Equals(entry.Key, action, StringComparison.Ordinal)
                && entry.Value.Any(key => requested.Contains(key, StringComparer.Ordinal)))
            .Select(entry => entry.Key)
            .ToArray();
        if (holders.Length != 0 && !swap)
        {
            string holder = holders[0];
            string key = requested.First(candidate => _bindings[holder].Contains(candidate, StringComparer.Ordinal));
            throw new InvalidOperationException($"Key '{key}' already answers '{holder}'; swap them explicitly or choose another key.");
        }

        if (holders.Length > 1)
        {
            throw new InvalidOperationException($"The requested controls collide with multiple actions ({string.Join(", ", holders)}); one rebind can swap with only one action.");
        }

        Dictionary<string, List<string>> candidate = CopyBindings(_bindings);
        candidate[action] = requested;
        if (holders.Length == 1)
        {
            candidate[holders[0]] = _bindings[action].ToList();
        }

        ValidateBindings(candidate, nameof(keys));
        ReplaceBindings(candidate);
    }

    /// <summary>Restores every default.</summary>
    /// <remarks>Sound levels are not controls and survive a controls reset, as the interface scale does.</remarks>
    public void Reset() { ReplaceBindings(CreateDefaultBindings()); _controller = null; SetLook(1, DaggerfallInput.Look.InvertVertical); }

    /// <summary>Serializes the bindings for the settings holder.</summary>
    public string Serialize() => JsonSerializer.Serialize(new DaggerfallControlPreferences(_bindings, LookSensitivity, InvertVertical, ActionDrivenTime, UiScale, _controller, _volumes, GroundCover, ClutterDistance,
        LampShadows.Lamps.ToString().ToLowerInvariant(), LampShadows.SectorShare, LampShadows.Outdoors, SurfaceRelief, ReliefDistance,
        InteriorExtrude, InteriorExtrudeDepth, InteriorExtrudeCutoff, InteriorExtrudeDistance, ExteriorExtrude, Modesty, CameraMotion), DaggerfallControlSettingsJsonContext.Default.DaggerfallControlPreferences);

    /// <summary>Parses a complete persisted binding set after validating every action and control.</summary>
    public static DaggerfallControlSettings Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        DaggerfallControlPreferences? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(json, DaggerfallControlSettingsJsonContext.Default.DaggerfallControlPreferences);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException($"Persisted controls are not the current preference layout: {exception.Message}", nameof(json), exception);
        }

        if (parsed is null || parsed.Bindings is null)
        {
            throw new ArgumentException("Persisted controls parse to no bindings.", nameof(json));
        }

        ValidateBindings(parsed.Bindings, nameof(json));
        if (parsed.Controller is { } controller) ValidateController(controller, nameof(json));
        return new DaggerfallControlSettings(parsed);
    }

    /// <summary>Complete Engine-owned physical mapping set for the declared semantic catalog.</summary>
    public ProductInputMapping[] PhysicalMappings() => Catalog.SelectMany(action =>
        KeysFor(action.Id).SelectMany((key, index) =>
        {
            bool keyboard = Enum.TryParse(key, out KeyboardControl control) && control != KeyboardControl.None;
            ProductInputMapping Mapping(string suffix, InputEdge edge) => new(
                Encoding.UTF8.GetBytes($"controls.{action.Id}.{index}{suffix}"), Encoding.UTF8.GetBytes(action.Id),
                keyboard ? InputTriggerKind.Key : InputTriggerKind.PointerButton,
                edge,
                default, keyboard ? control : default,
                keyboard ? default : Enum.Parse<PointerButton>(key), default, default, default,
                new InputContext("gameplay.default"u8.ToArray()));
            if (action.Category == "movement") return [Mapping("", InputEdge.Held)];
            return ReadsRelease(action.Id) ? [Mapping("", InputEdge.Pressed), Mapping(".released", InputEdge.Released)]
                : new[] { Mapping("", InputEdge.Pressed) };
        })).ToArray();

    private static Dictionary<string, List<string>> CreateDefaultBindings() =>
        Catalog.ToDictionary(action => action.Id, action => action.DefaultKeys.ToList(), StringComparer.Ordinal);

    private static Dictionary<string, List<string>> CopyBindings(IReadOnlyDictionary<string, List<string>> bindings) =>
        bindings.ToDictionary(entry => entry.Key, entry => entry.Value.ToList(), StringComparer.Ordinal);

    private void ReplaceBindings(Dictionary<string, List<string>> bindings)
    {
        _bindings.Clear();
        foreach ((string action, List<string> keys) in bindings)
        {
            _bindings.Add(action, keys);
        }
    }

    private static void ValidateBindings(IReadOnlyDictionary<string, List<string>> bindings, string parameterName)
    {
        foreach (string action in bindings.Keys)
        {
            if (!Catalog.Any(candidate => string.Equals(candidate.Id, action, StringComparison.Ordinal)))
            {
                throw new ArgumentOutOfRangeException(parameterName, action, "No semantic control action carries this id.");
            }
        }

        Dictionary<string, string> holders = new(StringComparer.Ordinal);
        foreach (DaggerfallControlAction action in Catalog)
        {
            if (!bindings.TryGetValue(action.Id, out List<string>? keys))
            {
                throw new ArgumentException($"Persisted controls omit required action '{action.Id}'.", parameterName);
            }

            foreach (string key in ValidateActionKeys(action.Id, keys, parameterName))
            {
                if (!holders.TryAdd(key, action.Id))
                {
                    throw new ArgumentException($"Key '{key}' is assigned to both '{holders[key]}' and '{action.Id}'.", parameterName);
                }
            }
        }
    }

    private static void ValidateController(IReadOnlyDictionary<string, List<int>> controller, string parameterName)
    {
        HashSet<int> held = [];
        foreach ((string action, List<int> buttons) in controller)
        {
            if (!IsControllerBindable(action))
                throw new ArgumentException($"Persisted controller bindings name '{action}', which takes no controller button.", parameterName);
            foreach (int button in buttons ?? throw new ArgumentException($"Action '{action}' has null controller buttons.", parameterName))
            {
                if (button is < 0 or >= ControllerButtonCount)
                    throw new ArgumentException($"Controller button {button} is not one the shell delivers.", parameterName);
                if (!held.Add(button))
                    throw new ArgumentException($"Controller button {button} is bound to more than one action.", parameterName);
            }
        }
    }

    private static List<string> ValidateActionKeys(string action, IReadOnlyList<string>? keys, string parameterName)
    {
        if (keys is null)
        {
            throw new ArgumentException($"Action '{action}' has null controls.", parameterName);
        }

        if (keys.Count == 0)
        {
            throw new ArgumentException($"Action '{action}' states no controls.", parameterName);
        }

        if (string.Equals(action, MenuAction, StringComparison.Ordinal)
            && (keys.Count != 1 || !string.Equals(keys[0], ReservedKey, StringComparison.Ordinal)))
        {
            throw new ArgumentException("The menu always answers Escape and cannot be rebound.", parameterName);
        }

        HashSet<string> uniqueKeys = new(StringComparer.Ordinal);
        List<string> validated = new(keys.Count);
        for (int index = 0; index < keys.Count; index++)
        {
            string? key = keys[index];
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException($"Action '{action}' has a null or empty control at index {index}.", parameterName);
            }

            if (!IsSupportedControl(key))
            {
                throw new ArgumentException($"Control '{key}' is not a supported Engine input control.", parameterName);
            }

            if (!string.Equals(action, MenuAction, StringComparison.Ordinal) && string.Equals(key, ReservedKey, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Key '{key}' is reserved for the menu and never rebinds.", parameterName);
            }

            if (!uniqueKeys.Add(key))
            {
                throw new ArgumentException($"Action '{action}' repeats control '{key}'.", parameterName);
            }

            validated.Add(key);
        }

        return validated;
    }

    private static bool IsSupportedControl(string key) =>
        Enum.TryParse(key, out KeyboardControl keyboard)
        && keyboard != KeyboardControl.None
        && Enum.IsDefined(keyboard)
        && string.Equals(key, keyboard.ToString(), StringComparison.Ordinal)
        || Enum.TryParse(key, out PointerButton pointer)
        && pointer != PointerButton.None
        && Enum.IsDefined(pointer)
        && string.Equals(key, pointer.ToString(), StringComparison.Ordinal);
}

internal sealed record DaggerfallControlPreferences(
    [property: JsonRequired] Dictionary<string, List<string>> Bindings,
    [property: JsonRequired] float LookSensitivity,
    [property: JsonRequired] bool InvertVertical,
    bool ActionDrivenTime = false,
    float? UiScale = null,
    Dictionary<string, List<int>>? Controller = null,
    Dictionary<string, float>? Volumes = null,
    bool GroundCover = true,
    float ClutterDistance = 1,
    string LampShadows = "main",
    float ShadowSectors = 1,
    bool OutdoorLampShadows = false,
    float SurfaceRelief = DaggerfallControlSettings.DefaultSurfaceRelief,
    float ReliefDistance = 1,
    bool InteriorExtrude = DaggerfallControlSettings.DefaultInteriorExtrude,
    float InteriorExtrudeDepth = DaggerfallControlSettings.DefaultInteriorExtrudeDepth,
    float InteriorExtrudeCutoff = DaggerfallControlSettings.DefaultInteriorExtrudeCutoff,
    float InteriorExtrudeDistance = DaggerfallControlSettings.DefaultInteriorExtrudeDistance,
    bool ExteriorExtrude = DaggerfallControlSettings.DefaultExteriorExtrude,
    bool Modesty = DaggerfallControlSettings.DefaultModesty,
    float CameraMotion = 1);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DaggerfallControlPreferences))]
internal partial class DaggerfallControlSettingsJsonContext : JsonSerializerContext;
