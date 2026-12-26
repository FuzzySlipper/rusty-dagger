using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Rusty.Engine;
using Rusty.Engine.Input;
using Rusty.Engine.Mechanics;
using WorldRpg.Host;
using WorldRpg.Kit;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>Controls and input: mapped actions, the pad, panel requests and how one delivery arbitrates attack against interaction.</summary>
public sealed class ControlsInputSessionTests
{
    [Fact]
    public void Mapped_map_press_requests_the_map_panel_and_turning_publishes_the_current_facing()
    {
        var inputs = ReadInputs(TestData.RepositoryRoot);
        List<string> releases = [];
        var content = new ContentFake(releases); PopulateContent(content, inputs);
        var spatial = SpatialFake.Create(releases);
        var engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using var session = DaggerfallSession.StartNew(engine.Context, new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults));
        float before = session.State.PlayerControl.YawRadians;
        session.Update(new ProductUpdate(OuterUpdate(1), [
            Down("map"),
            Input(InputEventKind.PointerDelta, x: 100, y: 0)]));
        Assert.Equal("map", engine.PublishedNested("panelRequest", "panel"));
        Assert.NotEqual(before, session.State.PlayerControl.YawRadians);
        var snapshot = Assert.IsType<Dictionary<string, object?>>(engine.Published());
        var view = Assert.IsType<Dictionary<string, object?>>(snapshot["view"]);
        Assert.Equal(session.State.PlayerControl.YawRadians, Convert.ToSingle(view["yawRadians"]));
    }

    [Fact]
    public void Mapped_attack_press_reaches_combat_once_without_held_or_catchup_replay()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        perception.Receipt = Receipt(new PerceptionPair(1, (ulong)HoldActor(1), 1d, 1d, PerceptionPairKind.Visible, 1d));
        AppearanceFake appearance = new(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance, perception.Service);
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        double before = session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(TrackId.Parse("health")).Current;
        double fatigueBefore = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current;
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60; // classic damage floors at zero; stage a swing this fixture can rely on
        session.Touches(HoldActor(1));
        session.Update(new ProductUpdate(new ProductUpdateFacts(ProductLifecycleState.Running, 1, 1, 1, 1, 60, 3, 0, 1d / 60d), [AttackDown, AttackDown, AttackUp]));
        // Two copies of one press are one admitted swing and one fatigue charge, and the damage itself
        // waits for the end of the swing's windup.
        Assert.Equal(before, session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(TrackId.Parse("health")).Current);
        Assert.True(session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("fatigue")).Current < fatigueBefore);
        ulong step = 4;
        RunSeconds(session, ref step, DaggerfallTuning.Defaults.Attacks.For("long-blade").Fast.Windup + 2d / 60d);
        double after = session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(TrackId.Parse("health")).Current;
        Assert.True(after < before);
        // Held input cannot start a second swing while the first is still playing.
        session.Update(new ProductUpdate(new ProductUpdateFacts(ProductLifecycleState.Running, 2, 1, 1, 100, 60, 3, 0, 1d / 60d),
            [AttackDown with { Edge = InputEdge.Held }]));
        Assert.Equal(after, session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(TrackId.Parse("health")).Current);
    }

    [Fact]
    public void Every_tuning_payload_agrees_with_the_rulesets_sticks()
    {
        foreach (string payload in Directory.GetFiles(Path.Combine(TestData.RepositoryRoot, "content/worldrpg/tuning"), "payload.json", SearchOption.AllDirectories))
            Assert.Equal(DaggerfallTuning.Defaults.ControllerInput, DaggerfallTuning.Read(TestContentFiles.ReadCopy(payload)).ControllerInput);
    }

    /// <summary>The Engine refuses two actions on one key at start, and the player would lose the menu without its key.</summary>
    [Fact]
    public void Every_action_has_its_own_name_words_group_and_keys_and_only_the_menu_is_fixed()
    {
        IReadOnlyList<InputAction> all = DaggerfallInput.All;
        Assert.Equal(all.Count, all.Select(action => action.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(all, action => Assert.True(action.Label.Length > 0 && action.Group.Length > 0 && action.Key != default, action.Name));
        Assert.Equal(all.Count, all.Select(action => action.Key).Distinct().Count());
        ControllerButton[] buttons = [.. all.Select(action => action.Button).Where(button => button != ControllerButton.None)];
        Assert.Equal(buttons.Length, buttons.Distinct().Count());
        Assert.Equal([DaggerfallInput.Menu], all.Where(action => action.FixedBecause.Length > 0));
    }

    [Fact]
    public void A_pad_alone_moves_and_turns_the_player_on_the_ordinary_input_path()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        DaggerfallTuning tuning = DaggerfallTuning.Defaults;

        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, tuning)))
        {
            // No keyboard and no synthetic pointer step: one stick pushed forward with the other
            // pushed right is the whole input slice.
            session.Update(new ProductUpdate(new ProductUpdateFacts(ProductLifecycleState.Running, 1, 1, 1, 1, 60, 1, 0, 1d / 60d),
            [
                PadAxis(ControllerAxis.Axis1, -1f),
                PadAxis(ControllerAxis.Axis2, 1f),
            ]));

            // Full deflection is one unit of planar intent, and the other stick turns the player from the start's yaw.
            Assert.Equal(new Vector2(0f, 1f), spatial.StepRequests[0].Command.PlanarIntent);
            Assert.Equal(inputs.InitialLook.YawRadians + (tuning.ControllerInput.LookYawRadiansPerSecond / 60f), session.State.PlayerControl.YawRadians, precision: 4);
        }
    }

    [Fact]
    public void The_pads_face_buttons_are_the_rulesets_actions_and_never_jump_or_crouch()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        PerceptionFake perception = PerceptionFake.Create();
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), perception.Service);

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults));
        ulong step = 1;
        foreach (ControllerButton button in new[] { ControllerButton.Button0, ControllerButton.Button1, ControllerButton.Button2 })
        {
            // Held across a step as a real press is: the standard FPS layout would read B as crouch and A as jump,
            // and a crouch in the step that activates lowers the reach query (#10282).
            int before = spatial.StepRequests.Count;
            session.Update(new ProductUpdate(OuterUpdate(step++), [PadButton(button, InputEdge.Pressed)]));
            session.Update(new ProductUpdate(OuterUpdate(step++), []));
            session.Update(new ProductUpdate(OuterUpdate(step++), [PadButton(button, InputEdge.Released)]));
            Assert.All(spatial.StepRequests.Skip(before), request =>
            {
                Assert.False(request.Command.CrouchRequested, $"{button} crouched.");
                Assert.False(request.Command.JumpPressed, $"{button} jumped.");
                Assert.False(request.Command.JumpHeld, $"{button} held a jump.");
            });
        }
        // B's use query starts where the standing player is, as the prompt's preview and the inspector do.
        Assert.Equal(session.State.PlayerControl.Position!.Value.ToVector(), perception.Requests[^1].Observers.Span[0].Origin);
    }

    [Fact]
    public void A_pad_button_asks_the_dom_for_the_menu_action_that_opens_that_panel()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));

        List<string> requested = [];
        using (DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults)))
        {
            // Collects a request only where the published revision moved, so the panel a button asks
            // for is read from the projection's own edge rather than from the call that made it.
            void Press(ControllerButton button, ulong step)
            {
                session.Update(new ProductUpdate(OuterUpdate(step), [PadButton(button, InputEdge.Pressed)]));
                string? panel = engine.PublishedNested("panelRequest", "panel");
                string? revision = engine.PublishedNested("panelRequest", "revision");
                if (panel is null || revision is null || requested.Count == int.Parse(revision, CultureInfo.InvariantCulture)) return;
                requested.Add(panel);
            }

            Assert.Null(engine.PublishedNested("panelRequest", "panel"));
            Press(ControllerButton.Button8, 1);
            Assert.Equal("inventory", engine.PublishedNested("panelRequest", "panel"));
            Assert.Equal("1", engine.PublishedNested("panelRequest", "revision"));
            Press(ControllerButton.Button3, 2);
            Assert.Equal("radial", engine.PublishedNested("panelRequest", "panel"));
            Assert.Equal("2", engine.PublishedNested("panelRequest", "revision"));
            Press(ControllerButton.Button9, 3);
            Assert.Equal("menu", engine.PublishedNested("panelRequest", "panel"));
            Assert.Equal("3", engine.PublishedNested("panelRequest", "revision"));

            // An action that opens no panel leaves the last request standing rather than clearing it:
            // clearing would retire a request the DOM may not have performed yet.
            Press(ControllerButton.Button0, 4);
            Assert.Equal("menu", engine.PublishedNested("panelRequest", "panel"));
            Assert.Equal("3", engine.PublishedNested("panelRequest", "revision"));

            // The player moves the pack to a free button: that button opens it and the old one no longer does.
            engine.PlayerOptions.Bind("inventory", ControllerButton.Button6);
            Press(ControllerButton.Button8, 6);
            Assert.Equal("3", engine.PublishedNested("panelRequest", "revision"));
            Press(ControllerButton.Button6, 7);
            Assert.Equal("inventory", engine.PublishedNested("panelRequest", "panel"));
            Assert.Equal("4", engine.PublishedNested("panelRequest", "revision"));
            // An action that starts without a button answers one the player gives it.
            engine.PlayerOptions.Bind("spell", ControllerButton.Button10);
            Press(ControllerButton.Button10, 9);
            Assert.Equal("spells", engine.PublishedNested("panelRequest", "panel"));
        }

        // The panel names are the DOM's own menu actions, so a request opens the panel that the menu's
        // button of the same name opens. There is no DOM harness in this repository, so the agreement
        // is pinned where the DOM spells it: as the data-action of a button in the DOM's own source.
        Assert.Equal(["inventory", "radial", "menu", "inventory", "spells"], requested);
        string dom = TestContentFiles.ReadText(Path.Combine(root, "src/ui/shell.ts"));
        Assert.All(requested.Where(panel => panel is not ("radial" or "menu")), panel => Assert.Contains($"data-action=\"{panel}\"", dom, StringComparison.Ordinal));
        // The menu itself is the action its toggle (Escape, and the radial's command) runs.
        Assert.Contains("action === 'menu'", TestContentFiles.ReadText(Path.Combine(root, "src/ui/menu.ts")), StringComparison.Ordinal);
        // The radial is a surface of its own rather than a menu panel, which the DOM opens on its own request.
        Assert.Contains("request?.panel === 'radial'", TestContentFiles.ReadText(Path.Combine(root, "src/ui/main.ts")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_payload_stick_that_cannot_work_is_refused()
    {
        Assert.ThrowsAny<Exception>(() => DaggerfallTuning.Read(MutatedTuning(TestData.RepositoryRoot, tuning => tuning["controllerInput"]!["deadzone"] = 1)));
        Assert.ThrowsAny<Exception>(() => DaggerfallTuning.Read(MutatedTuning(TestData.RepositoryRoot, tuning => tuning["controllerInput"]!["lookYawRadiansPerSecond"] = -1)));
    }

    [Fact]
    public void A_panel_request_is_an_event_that_stops_standing_once_the_dom_has_had_its_chance()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        session.Update(new ProductUpdate(OuterUpdate(1), [PadButton(ControllerButton.Button8, InputEdge.Pressed)]));
        Assert.Equal("inventory", engine.PublishedNested("panelRequest", "panel"));

        // A request that outlived the page that performed it would re-open a panel nobody asked for on
        // the next load, so it ages out on admitted world time like the message line does.
        for (ulong step = 2; step <= 62; step++) session.Update(new ProductUpdate(OuterUpdate(step), []));
        Assert.Null(engine.PublishedNested("panelRequest", "panel"));
        Assert.Null(session.LatestPanelRequest);
    }

    [Fact]
    public void Two_panel_buttons_in_one_slice_leave_the_later_request_standing()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));

        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        // One admitted slice can carry both presses, and one panel can open: the later press in the
        // fixed order is the one the DOM is asked for, and the earlier one is not silently preferred.
        session.Update(new ProductUpdate(OuterUpdate(1),
        [
            PadButton(ControllerButton.Button8, InputEdge.Pressed),
            PadButton(ControllerButton.Button9, InputEdge.Pressed),
        ]));

        Assert.Equal("menu", engine.PublishedNested("panelRequest", "panel"));
        Assert.Equal("2", engine.PublishedNested("panelRequest", "revision"));
    }

    [Fact]
    public void An_explicit_melee_strikes_without_any_input()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        double healthBefore = session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(Rusty.Engine.Mechanics.TrackId.Parse("health")).Current;
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60; // classic damage floors at zero; stage a swing this fixture can rely on
        session.Strike(new ExplicitMeleeRequest(1, HoldActor(1), 1, 1, .125));
        Assert.True(session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(Rusty.Engine.Mechanics.TrackId.Parse("health")).Current < healthBefore);
    }

    [Fact]
    public void A_key_the_player_moved_stays_moved_through_a_restart_and_a_load()
    {
        DaggerfallSiteProfile inputs = ReadInputs(TestData.RepositoryRoot);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        EngineContextFake engine = EngineContextFake.Create(content, SpatialFake.Create(releases).Service, new AppearanceFake(releases));
        ProductInputConfiguration input = new(default, default, ReadOnlyMemory<ProductInputDescriptor>.Empty, ReadOnlyMemory<ProductInputMapping>.Empty);
        using WorldRpgProduct product = new(new ProductCreateContext(engine.Context, FullContent(TestData.RepositoryRoot), input), new TestDaggerfallRuleset(), new GameBundleId("daggerfall.classic"));
        product.Start();
        NewGameSessionTests.Commit(RunningSession(product));
        product.Begin();
        string Attack() => RunningSession(product).PlaytestAction("attack").Key;
        Assert.Equal("Primary", Attack());
        engine.PlayerOptions.Bind("attack", KeyboardControl.KeyB);
        product.Update(new ProductUpdate(OuterUpdate(1), []));
        Assert.Equal("KeyB", Attack());
        product.Update(new ProductUpdate(OuterUpdate(2), [Ui("""{"action":"save-slot","label":"Keys are the player's"}""")]));
        product.Restart();
        Assert.Equal("KeyB", Attack());
        product.Update(new ProductUpdate(OuterUpdate(3), [Ui("""{"action":"load-slot","key":"slot-1"}""")]));
        FinishLoading(product, OuterUpdate(4));
        Assert.Equal("KeyB", Attack());
    }

    [Fact]
    public void Direct_interaction_input_consumes_a_coincident_direct_attack()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), PerceptionFake.Create().Service);
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));

        session.Update(new ProductUpdate(OuterUpdate(1), [
            .. Tap("attack"),
            .. Tap("interact"),
        ]));

        Assert.Null(session.State.Kit.Targeting.LastEvidence);
        Assert.Contains("No eligible target", session.ActivationPanel.View.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_slice_that_opens_an_interaction_admits_no_attack_in_either_order()
    {
        static ProductInputEvent Ui(string json) => Input(InputEventKind.DirectDigital) with
        {
            ValueKind = InputValueKind.ProductPayload,
            PayloadContract = "dagger.ui.action.v1"u8.ToArray(),
            PayloadData = Encoding.UTF8.GetBytes(json),
        };

        // Calibration, in a session that has not swung yet: the melee targeting policy records its
        // evidence before any admit or target check, so an attack alone in ordinary play proves the
        // payload reached combat. The loot fixture below cannot calibrate this way, because the melee
        // that registers its corpse leaves the weapon mid-strike and `CanStartPlayerAttack` false.
        using (DaggerfallSession control = FreshSession())
        {
            control.Update(new ProductUpdate(OuterUpdate(1), [Ui("{\"action\":\"attack\"}")]));
            Assert.NotNull(control.State.Kit.Targeting.LastEvidence);
        }

        // Either delivery order: the interaction still opens, so the pre-scan does not consume the
        // interaction it is protecting. The attack half of this pair cannot be observed in this
        // fixture for the strike reason above; the calibration session is what establishes the path.
        ProductInputEvent[][] slices =
        [
            [Ui("{\"action\":\"loot\"}"), Ui("{\"action\":\"attack\"}")],
            [Ui("{\"action\":\"attack\"}"), Ui("{\"action\":\"loot\"}")],
        ];
        foreach (ProductInputEvent[] slice in slices)
        {
            using DaggerfallSession session = LootableSession(out _);
            session.Update(new ProductUpdate(OuterUpdate(1), slice));
            Assert.Equal(ProductMode.Modal, session.PendingModeRequest);
        }
    }

    [Fact]
    public void The_gate_that_drops_a_batched_attack_is_sensitive_once_the_weapon_is_ready()
    {
        static ProductInputEvent Ui(string json) => Input(InputEventKind.DirectDigital) with
        {
            ValueKind = InputValueKind.ProductPayload,
            PayloadContract = "dagger.ui.action.v1"u8.ToArray(),
            PayloadData = Encoding.UTF8.GetBytes(json),
        };

        // A ready weapon needs the setup melee's strike latch cleared: the fixture's own swing leaves
        // CanStartPlayerAttack false until a Completed playback arrives, which is why every post-setup
        // attack negative passed with or without the gate.
        static void Ready(DaggerfallSession session, AppearanceFake appearance)
        {
            appearance.AdvanceReceiptForAll = CompletedMarker(1);
            session.Update(new ProductUpdate(OuterUpdate(1), []));
            session.Update(new ProductUpdate(OuterUpdate(2), []));
            appearance.AdvanceReceiptForAll = null;
        }

        // The batched negative, in both delivery orders: an attack in the same admitted slice as the
        // interaction reaches no combat, and this one is sensitive - with the gate deleted the melee
        // runs and the evidence is recorded.
        ProductInputEvent[][] slices =
        [
            [Ui("{\"action\":\"loot\"}"), Ui("{\"action\":\"attack\"}")],
            [Ui("{\"action\":\"attack\"}"), Ui("{\"action\":\"loot\"}")],
        ];
        foreach (ProductInputEvent[] slice in slices)
        {
            using DaggerfallSession batched = LootableSession(out AppearanceFake appearance);
            Ready(batched, appearance);
            batched.Update(new ProductUpdate(OuterUpdate(3), slice));
            Assert.Equal(ProductMode.Modal, batched.PendingModeRequest);
            Assert.Null(batched.State.Kit.Targeting.LastEvidence);
        }

        // The same-session positive control the negative needs: an attack alone reaches combat.
        using DaggerfallSession control = LootableSession(out AppearanceFake controlAppearance);
        Ready(control, controlAppearance);
        control.Update(new ProductUpdate(OuterUpdate(3), [Ui("{\"action\":\"attack\"}")]));
        Assert.NotNull(control.State.Kit.Targeting.LastEvidence);
    }

    [Fact]
    public void A_corpse_is_sighted_above_its_floor_contact_so_the_ground_it_lies_on_cannot_hide_it()
    {
        using DaggerfallSession session = LootableSession(out _, out PerceptionFake perception);
        WorldPoint feet = session.State.Actors.Get(HoldActor(1)).Position;
        session.Update(new ProductUpdate(OuterUpdate(3), [Ui("{\"action\":\"loot\"}")]));
        Vector3 sighted = perception.Requests.SelectMany(request => request.Targets.ToArray())
            .Select(target => { var (id, point) = target; return (Id: id, Point: point); })
            .Last(target => target.Id == (ulong)HoldActor(1)).Point;
        Assert.Equal(feet.X, sighted.X);
        Assert.Equal(feet.Z, sighted.Z);
        Assert.True(sighted.Y > feet.Y + .05F, $"The corpse at {feet} is sighted at {sighted}.");
        Assert.Equal(ProductMode.Modal, session.PendingModeRequest);
    }

    [Fact]
    public void A_spawned_exterior_encounter_corpse_is_sighted_above_terrain_and_opens_ordinary_loot()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        var exterior = Assembled(DaggerfallWorldProfileIds.Exterior(Charing));
        List<string> releases = [];
        ContentFake content = new(releases); PopulateContent(content, exterior);
        var spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        var perception = PerceptionFake.Create();
        var engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases), perception.Service);
        using var session = DaggerfallSession.StartNew(engine.Context, new(definitions, exterior, DaggerfallTuning.Defaults));
        Assert.Equal(DaggerfallWorldProfileKind.Exterior, session.Sites.ActiveProfile.Kind);
        float floorY = session.State.PlayerControl.Position!.Value.Y - .9f;
        spatial.FloorHit = request => request.Direction.Y < -.99f
            ? new SpatialHit { Present = true, Kind = SpatialHitKind.StaticMesh, Normal = Vector3.UnitY, Point = request.Origin with { Y = floorY } }
            : default;
        var request = new DaggerfallEncounterRequest(DaggerfallEncounterContext.WildernessDay, 1, Climate: 224);
        // Minimum rolls select this level band's first entry: a class enemy with carried gear,
        // so defeat creates a real lootable corpse rather than an empty animal marker.
        int entry = definitions.Encounters.Tables[DaggerfallEncounterPolicy.TableFor(request)]
            .Select((mobile, index) => (Mobile: mobile, Index: index))
            .First(value => value.Mobile is >= 128 and <= 145 && value.Index <= 14).Index;
        var encounter = session.WorldEncounters.Queue(request with { PlayerLevel = entry + 3 });
        Assert.NotNull(encounter.ActorDefinition);
        session.Update(new ProductUpdate(OuterUpdate(1), []));
        DaggerfallSavePayload afterSpawn = DaggerfallSavePayload.Read(session.CaptureSave());
        Assert.Empty(afterSpawn.Encounters.Pending);
        long actorId = Assert.Single(afterSpawn.ActiveDynamicActors(afterSpawn.Site.ActiveProfile!.Require()),
            actor => actor.Definition == encounter.ActorDefinition).EntityId;
        Assert.False(session.Sites.Projection.Inputs.ActorSprites.ContainsKey(actorId));
        int mobileId = Assert.IsType<int>(session.DefinitionsByActor[actorId].MobileId);
        Assert.True(session.Sites.Projection.Inputs.MobileSprites.ContainsKey(mobileId));

        AimActivationAt(session, actorId);
        session.State.Actors.Get(actorId).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60;
        session.Strike(new ExplicitMeleeRequest(1, actorId, 1, 2, .125));
        Assert.True(session.State.Actors.Get(actorId).IsDefeated);
        var corpse = session.Corpses[actorId];
        Assert.True(corpse.IsRegistered);
        // Model the reported terrain endpoint: floor-contact targets are occluded. Visibility
        // depends on the actual published point, rather than an unconditional Visible receipt.
        perception.Responder = request => Receipt(request.Observers.ToArray().SelectMany(observer =>
            request.Targets.ToArray().Select(target =>
            {
                var (id, point) = target;
                return new PerceptionPair(observer.Entity, id, 1, 1,
                    id == (ulong)actorId && point.Y > session.State.Actors.Get(actorId).Position.Y + .05f
                        ? PerceptionPairKind.Visible : PerceptionPairKind.Occluded, 1);
            })).ToArray());
        session.Update(new ProductUpdate(OuterUpdate(3), [Ui("""{"action":"loot"}""")]));
        // Exterior admission can rebase this step; compare both positions in the current local frame.
        WorldPoint feet = session.State.Actors.Get(actorId).Position;
        var sighted = perception.Requests.SelectMany(request => request.Targets.ToArray())
            .Select(target => { var (id, point) = target; return (Id: id, Point: point); })
            .Last(target => target.Id == (ulong)actorId).Point;
        Assert.Equal(feet.X, sighted.X);
        Assert.Equal(feet.Z, sighted.Z);
        Assert.True(sighted.Y > feet.Y + .05f, $"The exterior corpse at {feet} is sighted at {sighted}.");
        Assert.Equal(ProductMode.Modal, session.PendingModeRequest);
        session.ApplyProductMode(ProductMode.Modal); // The Host adopts the request and publishes its panel.
        Assert.StartsWith(actorId.ToString(CultureInfo.InvariantCulture) + ":", engine.PublishedNested("loot", "container"));
    }

    /// <summary>A session with one lootable corpse within reach, and the appearance it drives.</summary>
    private static DaggerfallSession LootableSession(out AppearanceFake appearance) => LootableSession(out appearance, out _);

    private static DaggerfallSession LootableSession(out AppearanceFake appearance, out PerceptionFake perception)
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile inputs = ReadInputs(root);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        SpatialFake spatial = SpatialFake.Create(releases);
        spatial.KeepPosition = true;
        perception = PerceptionFake.Create();
        appearance = new AppearanceFake(releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, appearance, perception.Service);
        DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, inputs, DaggerfallTuning.Defaults));
        session.State.Actors.Get(HoldActor(1)).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60; // classic damage floors at zero; stage a swing this fixture can rely on
        session.Strike(new ExplicitMeleeRequest(1, HoldActor(1), 1, 1, .125));
        AimActivationAt(session, HoldActor(1));
        CorpseContainer corpse = session.Corpses[HoldActor(1)];
        session.State.Containers.Add(corpse.Owner, [TestContainers.Gold("test.loot.3486", 5)]);
        perception.Receipt = Receipt(new PerceptionPair(1, (ulong)HoldActor(1), 2.25d, .5d, PerceptionPairKind.Visible, 1d));
        return session;
    }

    /// <summary>One physical controller axis event, as the shell publishes it.</summary>
    private static ProductInputEvent PadAxis(ControllerAxis axis, float value) =>
        Input(InputEventKind.ControllerAxis, x: value) with
        {
            Device = InputDevice.Controller,
            Channel = InputChannel.Axis,
            ValueKind = InputValueKind.Axis,
            ControllerAxis = axis,
            Phase = InputPhase.Axis,
            Provenance = InputProvenance.Physical,
        };
}
