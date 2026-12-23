using System.Text.Json;
using System.Xml.Linq;
using System.Text;
using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>Control settings validate complete changes before making them observable.</summary>
public sealed class DaggerfallControlSettingsTests
{
    [Fact]
    public void The_attack_and_the_guard_map_their_release_because_a_mapping_fires_on_its_one_edge()
    {
        ProductInputMapping[] mappings = new DaggerfallControlSettings().PhysicalMappings();
        InputEdge[] Edges(string action) => [.. mappings.Where(mapping => mapping.Intent.Span.SequenceEqual(System.Text.Encoding.UTF8.GetBytes(action))).Select(mapping => mapping.Edge).Order()];

        Assert.Equal([InputEdge.Pressed, InputEdge.Released], Edges("attack").Order());
        Assert.Equal([InputEdge.Pressed, InputEdge.Released], Edges("block").Order());
        Assert.Equal([InputEdge.Pressed], Edges("kick"));
        Assert.Equal([InputEdge.Held], Edges("move.forward"));
    }

    [Fact]
    public void Controller_buttons_rebind_with_conflicts_named_swaps_explicit_and_the_menu_and_movement_kept()
    {
        IReadOnlyList<WorldRpg.Kit.Controls.ControllerActionBinding> pad = DaggerfallTuning.Defaults.ControllerInput!.Actions;
        DaggerfallControlSettings settings = new();
        Assert.Equal([0], settings.ControllerButtons(pad)["attack"]);
        Assert.Equal([8], settings.ControllerButtons(pad)["inventory"]);
        // A free button: the action moves there.
        settings.RebindButton("spell", 6, pad);
        Assert.Equal([6], settings.ControllerButtons(pad)["spell"]);
        // A held button is refused naming its holder, unless swapped; the holder then takes the old buttons.
        InvalidOperationException held = Assert.Throws<InvalidOperationException>(() => settings.RebindButton("inventory", 0, pad));
        Assert.Contains("'attack'", held.Message, StringComparison.Ordinal);
        settings.RebindButton("inventory", 0, pad, swap: true);
        Assert.Equal([0], settings.ControllerButtons(pad)["inventory"]);
        Assert.Equal([8], settings.ControllerButtons(pad)["attack"]);
        // The menu keeps its button, and movement rides the stick.
        Assert.Throws<InvalidOperationException>(() => settings.RebindButton("rest", 9, pad));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.RebindButton("jump", 3, pad));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.RebindButton("menu", 3, pad));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.RebindButton("move.forward", 3, pad));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.RebindButton("rest", 16, pad));
        // The choice persists, and reset returns the authored layout.
        DaggerfallControlSettings restored = DaggerfallControlSettings.Parse(settings.Serialize());
        Assert.Equal([0], restored.ControllerButtons(pad)["inventory"]);
        Assert.Contains(restored.ControllerActions(pad), binding => binding.Action == DaggerfallControlSettings.InputAction("menu") && binding.Button == ControllerButton.Button9);
        restored.Reset();
        Assert.Equal([8], restored.ControllerButtons(pad)["inventory"]);
    }

    [Fact]
    public void Preferences_written_in_an_older_layout_are_refused_naming_what_is_missing_and_current_ones_round_trip()
    {
        // An earlier build stored the bindings as a bare action map, without the bindings wrapper or the look settings.
        ArgumentException old = Assert.Throws<ArgumentException>(() => DaggerfallControlSettings.Parse("""{"move.forward":["KeyW"]}"""));
        Assert.Contains("not the current preference layout", old.Message, StringComparison.Ordinal);
        Assert.Contains("bindings", old.Message, StringComparison.Ordinal);
        DaggerfallControlSettings current = new();
        current.SetUiScale(1.5f);
        Assert.Equal(current.Serialize(), DaggerfallControlSettings.Parse(current.Serialize()).Serialize());
    }

    [Fact]
    public void Every_physical_binding_names_a_digital_intent_declared_to_the_Engine()
    {
        XDocument project = XDocument.Load(Path.Combine(TestData.RepositoryRoot, "src/WorldRpg.Host/WorldRpg.Host.csproj"));
        var declared = project.Descendants("RustyEngineProductInputIntent")
            .ToDictionary(element => (string)element.Attribute("Include")!, element => (string)element.Attribute("Value")!);
        foreach (var mapping in new DaggerfallControlSettings().PhysicalMappings())
        {
            string intent = Encoding.UTF8.GetString(mapping.Intent.Span);
            Assert.True(declared.TryGetValue(intent, out string? kind), $"Undeclared physical intent: {intent}");
            Assert.Equal("digital", kind);
        }
    }

    [Fact]
    public void Physical_attack_mapping_uses_the_active_engine_gameplay_context()
    {
        DaggerfallControlSettings settings = new();
        settings.Rebind("attack", ["KeyB"]);

        ProductInputMapping attack = Assert.Single(settings.PhysicalMappings(), mapping =>
            mapping.Intent.Span.SequenceEqual("attack"u8) && mapping.Edge == InputEdge.Pressed);
        Assert.Equal(KeyboardControl.KeyB, attack.Keyboard);
        Assert.Equal("gameplay.default", Encoding.UTF8.GetString(attack.Context.Value.Span));
    }

    [Fact]
    public void Swap_round_trips_as_one_complete_binding_set()
    {
        DaggerfallControlSettings settings = new();

        settings.Rebind("move.forward", ["KeyS"], swap: true);
        DaggerfallControlSettings restored = DaggerfallControlSettings.Parse(settings.Serialize());

        Assert.Equal(["KeyS"], restored.KeysFor("move.forward"));
        Assert.Equal(["KeyW"], restored.KeysFor("move.backward"));
        Assert.Equal(settings.Serialize(), restored.Serialize());
    }

    [Fact]
    public void Rebind_rejects_invalid_complete_changes_without_mutating_bindings()
    {
        DaggerfallControlSettings settings = new();
        string before = settings.Serialize();

        InvalidOperationException multiConflict = Assert.Throws<InvalidOperationException>(() => settings.Rebind("move.forward", ["KeyS", "KeyD"], swap: true));
        Assert.Contains("multiple actions", multiConflict.Message, StringComparison.Ordinal);
        Assert.Equal(before, settings.Serialize());

        ArgumentException reservedAfterConflict = Assert.Throws<ArgumentException>(() => settings.Rebind("move.forward", ["KeyS", "Escape"], swap: true));
        Assert.Contains("reserved", reservedAfterConflict.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, settings.Serialize());

        ArgumentException menu = Assert.Throws<ArgumentException>(() => settings.Rebind("menu", ["KeyB"]));
        Assert.Contains("cannot be rebound", menu.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, settings.Serialize());
    }

    [Theory]
    [InlineData("")]
    [InlineData("NoSuchKey")]
    [InlineData("1")]
    public void Rebind_reports_empty_and_unknown_controls_without_mutating_bindings(string key)
    {
        DaggerfallControlSettings settings = new();
        string before = settings.Serialize();

        ArgumentException exception = Assert.Throws<ArgumentException>(() => settings.Rebind("attack", [key]));

        Assert.Contains(string.IsNullOrEmpty(key) ? "empty" : "not a supported", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, settings.Serialize());
    }

    [Fact]
    public void Rebind_reports_null_controls_without_mutating_bindings()
    {
        DaggerfallControlSettings settings = new();
        string before = settings.Serialize();

        ArgumentException exception = Assert.Throws<ArgumentException>(() => settings.Rebind("attack", [null!]));

        Assert.Contains("null", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, settings.Serialize());
    }

    [Fact]
    public void Persisted_controls_refuse_unknown_actions_and_invalid_controls()
    {
        Assert.Throws<ArgumentException>(() => DaggerfallControlSettings.Parse("not json"));
        Assert.Throws<ArgumentOutOfRangeException>(() => DaggerfallControlSettings.Parse(PersistedBindings(new("no-such-action", "KeyX"))));

        ArgumentException nullControl = Assert.Throws<ArgumentException>(() => DaggerfallControlSettings.Parse(PersistedBindings(new("attack", null))));
        Assert.Contains("null", nullControl.Message, StringComparison.OrdinalIgnoreCase);

        ArgumentException emptyControl = Assert.Throws<ArgumentException>(() => DaggerfallControlSettings.Parse(PersistedBindings(new("attack", ""))));
        Assert.Contains("empty", emptyControl.Message, StringComparison.OrdinalIgnoreCase);

        ArgumentException unknownControl = Assert.Throws<ArgumentException>(() => DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "NoSuchKey"))));
        Assert.Contains("not a supported", unknownControl.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ground cover is on and reaches its tuned distance by default; the player's choice of both round-trips, and a
    /// distance off its steps or outside its range is refused without changing the one in force.
    /// </summary>
    [Fact]
    public void Ground_cover_and_clutter_distance_default_on_and_full_and_round_trip_within_their_steps()
    {
        DaggerfallControlSettings settings = new();
        Assert.True(settings.GroundCover);
        Assert.Equal(1f, settings.ClutterDistance);
        Assert.True(DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "Primary"))).GroundCover);

        settings.SetGroundCover(false);
        settings.SetClutterDistance(1.6f);
        DaggerfallControlSettings read = DaggerfallControlSettings.Parse(settings.Serialize());
        Assert.False(read.GroundCover);
        Assert.Equal(1.6f, read.ClutterDistance, 4);

        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetClutterDistance(1.65f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetClutterDistance(2.1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetClutterDistance(.4f));
        Assert.Equal(1.6f, settings.ClutterDistance, 4);
    }

    /// <summary>
    /// Lamp shadows start where Patch chose (the main lamps, standard sectors, indoors only); the player's choice
    /// round-trips, and a sector size off its list is refused without changing the one in force.
    /// </summary>
    [Fact]
    public void Lamp_shadows_default_to_main_lamps_in_standard_sectors_and_round_trip()
    {
        DaggerfallControlSettings settings = new();
        Assert.Equal(DaggerfallLampShadowChoice.Default, settings.LampShadows);
        Assert.Equal(new DaggerfallLampShadowChoice(DaggerfallLampShadowLamps.Main, 1f, false), settings.LampShadows);
        Assert.Equal(DaggerfallLampShadowChoice.Default, DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "Primary"))).LampShadows);

        DaggerfallLampShadowChoice chosen = new(DaggerfallLampShadowLamps.Big, 0f, true);
        settings.SetLampShadows(chosen);
        Assert.Equal(chosen, DaggerfallControlSettings.Parse(settings.Serialize()).LampShadows);

        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetLampShadows(chosen with { SectorShare = 3f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetLampShadows(chosen with { Lamps = (DaggerfallLampShadowLamps)9 }));
        Assert.Equal(chosen, settings.LampShadows);
    }

    /// <summary>
    /// Surface relief defaults to 0.6 of each record's depth, as Patch chose (#10859), also for preferences saved before it
    /// existed; it round-trips from 0, which draws buildings flat, to 2 in tenths, and a strength off its steps or outside
    /// its range is refused without changing the one in force.
    /// </summary>
    [Fact]
    public void Surface_relief_defaults_to_six_tenths_and_round_trips_from_flat_to_double_in_tenths()
    {
        DaggerfallControlSettings settings = new();
        Assert.Equal(.6f, settings.SurfaceRelief);
        Assert.Equal(.6f, DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "Primary"))).SurfaceRelief);

        settings.SetSurfaceRelief(0);
        Assert.Equal(0f, DaggerfallControlSettings.Parse(settings.Serialize()).SurfaceRelief);
        settings.SetSurfaceRelief(2);
        Assert.Equal(2f, DaggerfallControlSettings.Parse(settings.Serialize()).SurfaceRelief, 4);

        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetSurfaceRelief(1.25f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetSurfaceRelief(2.1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetSurfaceRelief(-.1f));
        Assert.Equal(2f, settings.SurfaceRelief, 4);
    }

    /// <summary>
    /// Relief reaches its tuned fade (a share of 1) by default, also for preferences saved before the choice existed; it
    /// round-trips from half to twenty times in quarters, and a share off its steps or outside its range is refused without
    /// changing the one in force.
    /// </summary>
    [Fact]
    public void Relief_distance_defaults_to_the_tuned_reach_and_round_trips_from_half_to_twenty_times_in_quarters()
    {
        DaggerfallControlSettings settings = new();
        Assert.Equal(1f, settings.ReliefDistance);
        Assert.Equal(1f, DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "Primary"))).ReliefDistance);

        settings.SetReliefDistance(.5f);
        Assert.Equal(.5f, DaggerfallControlSettings.Parse(settings.Serialize()).ReliefDistance);
        settings.SetReliefDistance(20);
        Assert.Equal(20f, DaggerfallControlSettings.Parse(settings.Serialize()).ReliefDistance, 4);
        settings.SetReliefDistance(2.75f);
        Assert.Equal(2.75f, DaggerfallControlSettings.Parse(settings.Serialize()).ReliefDistance, 4);

        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetReliefDistance(1.1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetReliefDistance(20.25f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetReliefDistance(.25f));
        Assert.Equal(2.75f, settings.ReliefDistance, 4);
    }

    [Fact]
    public void Exterior_extrude_defaults_on_and_round_trips_while_surviving_reset()
    {
        DaggerfallControlSettings settings = new();
        Assert.True(settings.ExteriorExtrude);
        Assert.True(DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "Primary"))).ExteriorExtrude);

        settings.SetExteriorExtrude(false);
        DaggerfallControlSettings parsed = DaggerfallControlSettings.Parse(settings.Serialize());
        Assert.False(parsed.ExteriorExtrude);
        parsed.Reset();
        Assert.False(parsed.ExteriorExtrude);
    }

    /// <summary>Modesty (#11396) starts off, also for preferences saved before it, and a choice round-trips and outlives a controls reset.</summary>
    [Fact]
    public void Modesty_defaults_off_and_round_trips_while_surviving_reset()
    {
        Assert.False(new DaggerfallControlSettings().Modesty);
        Assert.False(DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "Primary"))).Modesty);

        DaggerfallControlSettings settings = new();
        settings.SetModesty(true);
        DaggerfallControlSettings parsed = DaggerfallControlSettings.Parse(settings.Serialize());
        Assert.True(parsed.Modesty);
        parsed.Reset();
        Assert.True(parsed.Modesty);
    }

    /// <summary>Camera motion starts full, also for preferences saved before it; a choice round-trips, and one off its steps is refused.</summary>
    [Fact]
    public void Camera_motion_defaults_full_round_trips_and_refuses_values_off_its_steps()
    {
        Assert.Equal(1f, DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "Primary"))).CameraMotion);

        DaggerfallControlSettings settings = new();
        settings.SetCameraMotion(0f);
        Assert.Equal(0f, DaggerfallControlSettings.Parse(settings.Serialize()).CameraMotion);
        foreach (float refused in (float[])[-.25f, 1.25f, .3f, float.NaN])
            Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetCameraMotion(refused));
    }

    [Fact]
    public void Interior_extrude_defaults_round_trip_and_reject_off_step_or_out_of_range_values()
    {
        DaggerfallControlSettings settings = new();
        Assert.True(settings.InteriorExtrude);
        Assert.Equal(1f, settings.InteriorExtrudeDepth, 4);
        Assert.Equal(.35f, settings.InteriorExtrudeCutoff, 4);
        Assert.Equal(1f, settings.InteriorExtrudeDistance, 4);

        DaggerfallControlSettings legacy = DaggerfallControlSettings.Parse(PersistedBindings(new("attack", "Primary")));
        Assert.True(legacy.InteriorExtrude);
        Assert.Equal(1f, legacy.InteriorExtrudeDepth, 4);
        Assert.Equal(.35f, legacy.InteriorExtrudeCutoff, 4);
        Assert.Equal(1f, legacy.InteriorExtrudeDistance, 4);

        settings.SetInteriorExtrude(false);
        settings.SetInteriorExtrudeDepth(1.4f);
        settings.SetInteriorExtrudeCutoff(.45f);
        settings.SetInteriorExtrudeDistance(2.25f);
        DaggerfallControlSettings parsed = DaggerfallControlSettings.Parse(settings.Serialize());
        Assert.False(parsed.InteriorExtrude);
        Assert.Equal(1.4f, parsed.InteriorExtrudeDepth, 4);
        Assert.Equal(.45f, parsed.InteriorExtrudeCutoff, 4);
        Assert.Equal(2.25f, parsed.InteriorExtrudeDistance, 4);
        Assert.Equal(1.4f, parsed.InteriorExtrudeTuning.DepthScale, 4);
        Assert.Equal(.45f, parsed.InteriorExtrudeTuning.Cutoff, 4);
        Assert.Equal(2.25f, parsed.InteriorExtrudeTuning.DistanceScale, 4);

        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeDepth(.1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeDepth(2.1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeDepth(1.05f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeCutoff(.05f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeCutoff(.75f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeCutoff(.33f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeDistance(.25f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeDistance(3.25f));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetInteriorExtrudeDistance(1.1f));
        Assert.Equal(1.4f, settings.InteriorExtrudeDepth, 4);
        Assert.Equal(.45f, settings.InteriorExtrudeCutoff, 4);
        Assert.Equal(2.25f, settings.InteriorExtrudeDistance, 4);
    }

    private static string PersistedBindings(KeyValuePair<string, string?> replacement)
    {
        Dictionary<string, List<string>?> bindings = new(StringComparer.Ordinal);
        foreach (DaggerfallControlAction action in DaggerfallControlSettings.Catalog)
        {
            bindings.Add(action.Id, action.DefaultKeys.ToList());
        }
        bindings[replacement.Key] = replacement.Value is null ? null : [replacement.Value];
        return JsonSerializer.Serialize(new { bindings, lookSensitivity = 1f, invertVertical = true });
    }
}
