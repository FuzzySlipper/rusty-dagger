using WorldRpg.Kit.Combat;
using System.Numerics;
using System.Reflection;
using System.Text;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>Actor sprite presentation: directional sectors, rest states, attack alternates, markers, hit variants and blood effects.</summary>
public sealed class ActorSpritePresentationTests
{
    [Fact]
    public void Calendar_season_rebinds_the_existing_engine_material_and_returns_to_summer()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases); var source = MediaInputs();
        var profile = new DaggerfallSiteProfile(source.Project, source.Geometry, source.WorldAppearance, source.InitialLook,
            [new NormalizedMaterial(0, "summer.png", Hash) { WinterTexture = new("winter.png", Hash) }], source.ActorSprites);
        ContentFake content = MediaContent(releases);
        content.Add("summer.png", Hash);
        content.Add("winter.png", Hash);
        using var presentation = new DaggerfallSiteAppearance(content, graphics, profile);
        presentation.SetExteriorSeason(World.DaggerfallExteriorSeason.Winter);
        var winter = Assert.Single(graphics.MaterialUpdates);
        presentation.SetExteriorSeason(World.DaggerfallExteriorSeason.Winter);
        Assert.Single(graphics.MaterialUpdates);
        presentation.SetExteriorSeason(World.DaggerfallExteriorSeason.Summer);
        Assert.Equal(2, graphics.MaterialUpdates.Count);
        Assert.NotEqual(winter.Replacement, graphics.MaterialUpdates[1].Replacement);
        Assert.Contains("winter.png", graphics.OpenedResourcePaths);
    }

    [Fact]
    public void A_classic_light_sprite_takes_the_light_and_shines_through_its_own_texture_at_the_lamps_level()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        DaggerfallSiteDecoration Decoration(string id, string path, (int, int) source, bool lamp)
        {
            NormalizedBillboardSprite sprite = new(path, Hash, 8, 8, [new NormalizedAtlasFrame(0, 0, 0, 8, 8)], 0, new(.5f, 0f), Vector2.One);
            return new(id, new(0, 0, 0), true, sprite, sprite, source, source, lamp);
        }
        // The import marks the campfire a burning lamp; the barrel is a plain sprite.
        DaggerfallSiteProfile profile = MediaInputs(decorations: [Decoration("torch", "scenery/torch.png", (210, 1), lamp: true), Decoration("barrel", "scenery/barrel.png", (205, 0), lamp: false)]);
        ContentFake content = MediaContent(releases);
        content.Add("scenery/torch.png", Hash);
        content.Add("scenery/barrel.png", Hash);
        using var presentation = new DaggerfallSiteAppearance(content, graphics, profile);

        SpriteFromAtlasRequest torch = graphics.SpriteRequests.Single(request => request.Material.EmissionMap != default);
        Assert.Equal(SpriteLightingMode.Synthetic, torch.Material.Lighting);
        Assert.Equal(Vector3.One, torch.Material.EmissionColor);
        // A sprite that gives light casts no shadow; the barrel beside it stands in the world and casts.
        Assert.Equal(SpriteShadowPolicy.None, torch.Material.Shadow);
        Assert.Contains(graphics.SpriteRequests, request => request.Material == DaggerfallSiteAppearance.CastingSprite);

        presentation.UpdateLampGlow(1.5f);
        Assert.Equal(1.5f, Assert.Single(graphics.EmissionUpdates).Intensity);
    }

    [Fact]
    public void A_sprite_with_its_own_glow_shines_through_that_glow_at_the_creature_level()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("sprite/enemy-glow.png", Hash);
        DaggerfallSiteProfile inputs = MediaInputs();
        NormalizedActorSprite ghost = inputs.ActorSprites.Values.Single() with { Glow = new("sprite/enemy-glow.png", Hash) };
        using var presentation = new DaggerfallSiteAppearance(content, graphics, inputs);
        Assert.DoesNotContain(graphics.SpriteRequests, request => request.Material.EmissionMap != default);

        presentation.AddActor(21, ghost);

        SpriteMaterialDescriptor drawn = graphics.SpriteRequests[^1].Material;
        Assert.Equal(Vector3.One, drawn.EmissionColor);
        Assert.Equal(DaggerfallTuning.Defaults.SiteLighting.CreatureGlow, drawn.EmissionIntensity);
        Assert.NotEqual(default, drawn.EmissionMap);
        Assert.Contains("sprite/enemy-glow.png", graphics.OpenedResourcePaths);
    }

    private static readonly Vector2 Flicker = new(.1f, 1.5f);

    [Fact]
    public void Window_glass_lights_only_at_its_level_and_follows_the_season_without_changing_the_texture()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases); var source = MediaInputs();
        var profile = new DaggerfallSiteProfile(source.Project, source.Geometry, source.WorldAppearance, source.InitialLook,
            [new NormalizedMaterial(0, "summer.png", Hash)
            {
                WinterTexture = new("winter.png", Hash),
                SummerGlass = new("summer-glass.png", Hash), WinterGlass = new("winter-glass.png", Hash),
            }], source.ActorSprites);
        ContentFake content = MediaContent(releases);
        foreach (string path in new[] { "summer.png", "winter.png", "summer-glass.png", "winter-glass.png" }) content.Add(path, Hash);
        using var presentation = new DaggerfallSiteAppearance(content, graphics, profile);
        Vector3 warm = new(1f, .5f, 0f);

        presentation.UpdateWindowGlass(warm, .8f, Flicker);
        MaterialRequest lit = Assert.Single(graphics.MaterialUpdates).Replacement;
        Assert.Equal(warm, lit.EmissionColor);
        Assert.Equal(.8f, lit.EmissionIntensity);

        presentation.UpdateWindowGlass(warm, .8f, Flicker);
        Assert.Single(graphics.MaterialUpdates);

        presentation.UpdateWindowGlass(warm, 0f, Flicker);
        MaterialRequest dark = graphics.MaterialUpdates[1].Replacement;
        Assert.Equal(0f, dark.EmissionIntensity);
        Assert.Equal(lit.EmissionMap, dark.EmissionMap);

        presentation.SetExteriorSeason(World.DaggerfallExteriorSeason.Winter);
        Assert.NotEqual(lit.EmissionMap, graphics.MaterialUpdates[2].Replacement.EmissionMap);
        Assert.Contains("winter-glass.png", graphics.OpenedResourcePaths);
    }

    /// <summary>
    /// A refreshed window glows through its own glass, and the glass the import cut from the classic window is opened only
    /// when classic art draws the wall; a refreshed surface over a classic window without glass of its own is refused by name.
    /// </summary>
    [Fact]
    public void A_refreshed_window_glows_through_its_own_glass_and_opens_the_classic_glass_only_for_classic_art()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases); var source = MediaInputs();
        var profile = new DaggerfallSiteProfile(source.Project, source.Geometry, source.WorldAppearance, source.InitialLook,
            [new NormalizedMaterial(0, "materials/texture-312-3.png", Hash) { SummerGlass = new("materials/texture-312-3-glass.png", Hash) }], source.ActorSprites);
        ContentFake content = MediaContent(releases);
        foreach (string path in new[] { "materials/texture-312-3.png", "materials/texture-312-3-glass.png", "refreshed/surfaces/texture-312-3.png", "refreshed/surfaces/texture-312-3-glass.png" })
            content.Add(path, Hash);
        DaggerfallArtReplacements Art(string glass) => DaggerfallArtReplacements.Read(System.Text.Encoding.UTF8.GetBytes($$$"""
            {"artReplacements": {"images": [], "surfaces": [{"replaces": {"archive": 312, "record": 3},
              "path": "refreshed/surfaces/texture-312-3.png", "byteLength": 1, "sha256": "0000000000000001000000000000000200000000000000030000000000000004",
              "width": 128, "height": 256{{{glass}}}}]}}
            """), "test.art");
        DaggerfallArtReplacements art = Art(""", "glass": {"path": "refreshed/surfaces/texture-312-3-glass.png", "byteLength": 1, "sha256": "0000000000000001000000000000000200000000000000030000000000000004", "width": 128, "height": 256}""");
        bool refreshed = true;
        using var presentation = new DaggerfallSiteAppearance(content, graphics, profile,
            configure: site => site.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, art, () => refreshed));
        Assert.Contains("refreshed/surfaces/texture-312-3-glass.png", graphics.OpenedResourcePaths);
        Assert.DoesNotContain("materials/texture-312-3-glass.png", graphics.OpenedResourcePaths);
        presentation.UpdateWindowGlass(Vector3.One, .8f, Flicker);
        MaterialRequest own = Assert.Single(graphics.MaterialUpdates).Replacement;
        Assert.Equal(.8f, own.EmissionIntensity);

        using ActorsState actors = EmptyActors();
        refreshed = false;
        presentation.Publish(actors);
        Assert.Contains("materials/texture-312-3-glass.png", graphics.OpenedResourcePaths);
        Assert.NotEqual(own.EmissionMap, graphics.MaterialUpdates[^1].Replacement.EmissionMap);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => new DaggerfallSiteAppearance(content, graphics, profile,
            configure: site => site.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, Art(""), () => true)));
        Assert.Contains("materials/texture-312-3.png", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_surface_with_no_glass_takes_no_update_when_the_windows_light()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases); var source = MediaInputs();
        var profile = new DaggerfallSiteProfile(source.Project, source.Geometry, source.WorldAppearance, source.InitialLook,
            [new NormalizedMaterial(0, "summer.png", Hash)], source.ActorSprites);
        ContentFake content = MediaContent(releases);
        content.Add("summer.png", Hash);
        using var presentation = new DaggerfallSiteAppearance(content, graphics, profile);

        presentation.UpdateWindowGlass(Vector3.One, 1f, Flicker);

        Assert.Empty(graphics.MaterialUpdates);
    }

    /// <summary>
    /// A wall material whose texture record the refreshed art set has a surface for draws it while refreshed art is drawn,
    /// season by season: a season whose record the set has no surface for draws its classic texture. Season and art
    /// changes update the material only when its texture changes.
    /// </summary>
    [Fact]
    public void Refreshed_surfaces_replace_each_season_texture_they_cover_and_follow_the_art_choice()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases); var source = MediaInputs();
        var profile = new DaggerfallSiteProfile(source.Project, source.Geometry, source.WorldAppearance, source.InitialLook,
            [new NormalizedMaterial(0, "materials/texture-312-1.png", Hash) { WinterTexture = new("materials/texture-313-1.png", Hash) }], source.ActorSprites);
        ContentFake content = MediaContent(releases);
        foreach (string path in new[] { "materials/texture-312-1.png", "materials/texture-313-1.png", "refreshed/surfaces/texture-312-1.png" })
            content.Add(path, Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(System.Text.Encoding.UTF8.GetBytes("""
            {"artReplacements": {"images": [], "surfaces": [{"replaces": {"archive": 312, "record": 1},
              "path": "refreshed/surfaces/texture-312-1.png", "byteLength": 1, "sha256": "0000000000000001000000000000000200000000000000030000000000000004",
              "width": 128, "height": 256}]}}
            """), "test.art");
        bool refreshed = false;
        using var presentation = new DaggerfallSiteAppearance(content, graphics, profile);
        presentation.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, art, () => refreshed);
        Assert.Contains("refreshed/surfaces/texture-312-1.png", graphics.OpenedResourcePaths);
        Assert.Empty(graphics.MaterialUpdates);
        using ActorsState actors = EmptyActors();

        refreshed = true;
        presentation.Publish(actors);
        var summer = Assert.Single(graphics.MaterialUpdates);
        presentation.Publish(actors);
        Assert.Single(graphics.MaterialUpdates);
        // Winter has no refreshed surface, so it draws the classic winter texture in either art set.
        presentation.SetExteriorSeason(World.DaggerfallExteriorSeason.Winter);
        Assert.Equal(2, graphics.MaterialUpdates.Count);
        refreshed = false;
        presentation.Publish(actors);
        Assert.Equal(2, graphics.MaterialUpdates.Count);
        presentation.SetExteriorSeason(World.DaggerfallExteriorSeason.Summer);
        Assert.Equal(3, graphics.MaterialUpdates.Count);
        Assert.NotEqual(summer.Replacement, graphics.MaterialUpdates[2].Replacement);
    }

    [Fact]
    public void A_quest_person_draws_refreshed_art_without_opening_its_classic_billboard_until_classic_art_is_asked_for()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("refreshed/people/texture-182-record-000.png", Hash);
        content.Add("person.png", Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""
            {"artReplacements": {"images": [], "people": [{"replaces": {"archive": 182, "record": 0}, "path": "refreshed/people/texture-182-record-000.png",
              "byteLength": 1, "sha256": "0000000000000001000000000000000200000000000000030000000000000004", "width": 20, "height": 40,
              "frames": [{"x": 0, "y": 0, "width": 20, "height": 40}], "placement": {"size": {"width": 3, "height": 7}, "pivot": {"x": 0.5, "y": 0.4}, "foot": {"x": 0.45, "y": 0}}}]}}
            """), "test.art");
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using ActorsState actors = ActorsAt(new WorldPoint(0F, 0F, 0F));
        ActorState questor = actors.CreateActor(40, new Rusty.Engine.Entities.EntityTypeId(DaggerfallActorKinds.StaticNpc),
            HealthyMechanics(), new ActorPose(new WorldPoint(1F, 0F, 1F), 0F), "health");
        questor.Actor.Add(new ActorRenderComponent(ActorVisualSpec.Billboard(182, 0)));
        bool refreshed = true;
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs());
        presentation.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, art, () => refreshed);
        presentation.AdmitActor(40, billboard.Standing((182, 0)));
        Appearance Drawn()
        {
            presentation.Publish(actors, new Dictionary<long, WorldRpg.Rulesets.Daggerfall.Modules.Loot.DaggerfallGroundContainer>());
            return Assert.Single(graphics.Snapshots[^1], fact => fact.Transform.Translation == new Vector3(1F, 0F, 1F)).Appearance;
        }
        Appearance person = Drawn();
        Assert.Contains("refreshed/people/texture-182-record-000.png", graphics.OpenedResourcePaths);
        Assert.DoesNotContain("person.png", graphics.OpenedResourcePaths);
        // Unified standing questor draws at its own size on its own foot pivot, matching static people.
        Assert.Equal((new Vector2(3F, 7F), new Vector2(.45F, 0F)), (graphics.SpriteRequests[^1].Size, graphics.SpriteRequests[^1].Pivot));

        presentation.BuildClassic();
        Assert.Contains("person.png", graphics.OpenedResourcePaths);
        refreshed = false;
        Assert.NotEqual(person, Drawn());
    }

    /// <summary>
    /// Den #11224, #11228: a standing billboard has no move or strike states of its own, and while the refreshed art draws
    /// its refreshed sprite its classic one is never built; yet its actor's activity reaches the depiction of its look: it
    /// moves as it gives chase, strikes and flinches, and returns to its rest by the activity's own length.
    /// </summary>
    [Fact]
    public void A_billboards_activity_reaches_its_looks_depiction_though_no_classic_sprite_plays_it()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("refreshed/people/texture-182-record-017.png", Hash);
        content.Add("person.png", Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""
            {"artReplacements": {"images": [], "people": [{"replaces": {"archive": 182, "record": 17}, "path": "refreshed/people/texture-182-record-017.png",
              "byteLength": 1, "sha256": "0000000000000001000000000000000200000000000000030000000000000004", "width": 20, "height": 40,
              "frames": [{"x": 0, "y": 0, "width": 20, "height": 40}], "placement": {"size": {"width": 3, "height": 7}, "pivot": {"x": 0.5, "y": 0.4}, "foot": {"x": 0.45, "y": 0}}}]}}
            """), "test.art");
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using ActorsState actors = ActorsAt(new WorldPoint(0F, 0F, 0F));
        ActorState hire = actors.CreateActor(41, new Rusty.Engine.Entities.EntityTypeId(DaggerfallActorKinds.StaticNpc),
            HealthyMechanics(), new ActorPose(new WorldPoint(1F, 0F, 1F), 0F), "health");
        hire.Actor.Add(new ActorRenderComponent(ActorVisualSpec.Billboard(182, 17, "npc-470", "male")));
        RecordingFighters fighters = new();
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs());
        presentation.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, art, () => true);
        presentation.UseEnemySplats(() => fighters, [DaggerfallSpectralParticles.Wisps, DaggerfallSpectralParticles.Motes]);
        presentation.AdmitActor(41, billboard.Standing((182, 17)));
        string Shown(ulong step)
        {
            Draw(presentation, actors, step);
            return fighters.Shown[^1];
        }
        Assert.Equal("npc-470:Idle", Shown(1));
        Assert.DoesNotContain("person.png", graphics.OpenedResourcePaths);
        hire.Activity.Rest(ActorActivityKind.Move, 1, 1);
        Assert.Equal("npc-470:Move", Shown(1));
        hire.Activity.Start(ActorActivityKind.Strike, 1, 2, steps: 3);
        uint strike = hire.Activity.At(1, 2).Sequence;
        Assert.Equal(("npc-470:Strike", strike), (Shown(2), fighters.Sequences[^1]));
        Assert.Equal("npc-470:Strike", Shown(4));
        hire.Activity.Start(ActorActivityKind.Flinch, 1, 4, steps: 2);
        Assert.Equal("npc-470:Flinch", Shown(4));
        Assert.Equal("npc-470:Flinch", Shown(5));
        // Nothing but the activity's length returns it to its rest.
        Assert.Equal("npc-470:Move", Shown(6));
        Assert.DoesNotContain("person.png", graphics.OpenedResourcePaths);
    }

    /// <summary>Den #11343: a splat character draws at the scale chosen for it, standing where its actor stands.</summary>
    [Fact]
    public void A_splat_figure_draws_at_its_chosen_scale_on_its_actors_feet()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("person.png", Hash);
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using ActorsState actors = ActorsAt(new WorldPoint(0F, 0F, 0F));
        ActorState giant = actors.CreateActor(41, new Rusty.Engine.Entities.EntityTypeId(DaggerfallActorKinds.StaticNpc),
            HealthyMechanics(), new ActorPose(new WorldPoint(1F, 0F, 1F), 0F), "health");
        giant.Actor.Add(new ActorRenderComponent(ActorVisualSpec.DirectionalMobile(16, null)));
        using Appearance figure = new(new AppearanceHandle(77), static () => { });
        RecordingFighters fighters = new() { Drawn = new(figure, 1.75F) };
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs());
        presentation.UseEnemySplats(() => fighters, [DaggerfallSpectralParticles.Wisps, DaggerfallSpectralParticles.Motes]);
        presentation.AdmitActor(41, billboard.Standing((182, 17)));
        presentation.Advance(OuterUpdate(1));
        List<AppearanceFact> facts = [];
        presentation.AppendActorFacts(facts, actors, DaggerfallPresentationObjectIds.ActiveLocationSlot);
        AppearanceFact drawn = Assert.Single(facts, fact => fact.Appearance == figure);
        Assert.Equal((new Vector3(1F, 0F, 1F), new Vector3(1.75F)), (drawn.Transform.Translation, drawn.Transform.Scale));
    }

    /// <summary>
    /// Den #11505: a spectre drawn as its splat body casts no shadow, as its spec's noShadow says, and is wreathed in wisps
    /// and motes rising from up its body that follow it, the wisps playing the art pack's wisp strands and the motes glowing
    /// on what is behind them; a foe that casts a shadow keeps it and is wreathed in none; and the wreath goes once the
    /// spectre is no longer drawn as its splat body.
    /// </summary>
    [Fact]
    public void A_spectre_drawn_as_its_splat_body_casts_no_shadow_and_is_wreathed_in_wisps_and_motes_that_follow_it()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("person.png", Hash);
        content.Add("refreshed/glow.png", Hash);
        content.Add("refreshed/wisp.png", Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""
            {"artReplacements": {"images": [], "effectGlow": {"path": "refreshed/glow.png", "byteLength": 1,
              "sha256": "0000000000000001000000000000000200000000000000030000000000000004"},
              "effectWisp": {"path": "refreshed/wisp.png", "byteLength": 1, "frames": 8,
              "sha256": "0000000000000001000000000000000200000000000000030000000000000004"}}}
            """), "test.art");
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using ActorsState actors = ActorsAt(new WorldPoint(0F, 0F, 0F));
        ActorState lysandus = actors.CreateActor(41, new Rusty.Engine.Entities.EntityTypeId(DaggerfallActorKinds.StaticNpc),
            HealthyMechanics(), new ActorPose(new WorldPoint(1F, 0F, 1F), 0F), "health");
        lysandus.Actor.Add(new ActorRenderComponent(ActorVisualSpec.DirectionalMobile(43, null) with { LookId = "npc-075" }));
        ActorState giant = actors.CreateActor(42, new Rusty.Engine.Entities.EntityTypeId(DaggerfallActorKinds.StaticNpc),
            HealthyMechanics(), new ActorPose(new WorldPoint(5F, 0F, 5F), 0F), "health");
        giant.Actor.Add(new ActorRenderComponent(ActorVisualSpec.DirectionalMobile(16, null)));
        using Appearance figure = new(new AppearanceHandle(77), static () => { });
        RecordingFighters fighters = new() { Drawn = new(figure, 1F) };
        PresentationRecorder particles = PresentationRecorder.Create();
        DaggerfallSpectralParticles wisps = DaggerfallSpectralParticles.Wisps, motes = DaggerfallSpectralParticles.Motes;
        int emitters = wisps.Heights.Length + motes.Heights.Length;
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs(), definitions: TestPayload.Definitions);
        presentation.UseEffectArt(particles.Service, AnimationRecorder.Create().Service, art, () => true);
        presentation.UseEnemySplats(() => fighters, [wisps, motes]);
        presentation.AddActor(41, billboard.Standing((182, 17)), mobileId: 43);
        presentation.AddActor(42, billboard.Standing((182, 17)), mobileId: 16);
        List<AppearanceFact> Drawn(ulong step)
        {
            presentation.Advance(OuterUpdate(step));
            List<AppearanceFact> facts = [];
            presentation.AppendActorFacts(facts, actors, DaggerfallPresentationObjectIds.ActiveLocationSlot);
            return facts;
        }

        List<AppearanceFact> first = Drawn(1);
        ulong Id(long actor) => DaggerfallPresentationObjectIds.Gameplay(actor, "Actor");
        Assert.Equal(ShadowCasting.None, first.Single(fact => fact.ObjectId == Id(41)).ShadowCasting);
        Assert.Equal(ShadowCasting.Cast, first.Single(fact => fact.ObjectId == Id(42)).ShadowCasting);
        Assert.Equal(emitters, particles.Created.Count);
        PresentationParticleDescriptor wisp = particles.Created[0], mote = particles.Created[^1];
        Assert.Equal(new Vector3(1F, wisps.Heights[0], 1F), wisp.Anchor.Position);
        Assert.Equal(new Vector3(1F, motes.Heights[^1], 1F), mote.Anchor.Position);
        Assert.Equal((8, PresentationParticleBlendMode.Alpha), (wisp.SpriteFrameCount, wisp.Blend));
        Assert.Equal((1, PresentationParticleBlendMode.Additive), (mote.SpriteFrameCount, mote.Blend));

        // It follows him as he moves.
        lysandus.ApplyPose(new ActorPose(new WorldPoint(2F, 0F, 3F), 0F));
        Drawn(2);
        Assert.Equal(emitters, particles.Created.Count);
        Assert.Equal(new Vector3(2F, motes.Heights[^1], 3F), particles.Updated[^1].Anchor.Position);

        // Drawn as his classic sprite, he is wreathed in nothing: it is released once the update that retired it is over.
        fighters.Drawn = null;
        Drawn(3);
        presentation.BeginAdmittedUpdate();
        presentation.BeginAdmittedUpdate();
        Assert.Equal(emitters, particles.Released);
    }

    /// <summary>
    /// Den #11534: a loaded game draws its spectres before the game it replaces lets go of its own, and the Engine knows an
    /// emitter by the identity it was made under, so the two games' wreaths carry different ones.
    /// </summary>
    [Fact]
    public void A_spectres_wreath_outlives_the_game_a_loaded_one_replaced()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("person.png", Hash);
        content.Add("refreshed/glow.png", Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""
            {"artReplacements": {"images": [], "effectGlow": {"path": "refreshed/glow.png", "byteLength": 1,
              "sha256": "0000000000000001000000000000000200000000000000030000000000000004"}}}
            """), "test.art");
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using ActorsState actors = ActorsAt(new WorldPoint(0F, 0F, 0F));
        actors.CreateActor(41, new Rusty.Engine.Entities.EntityTypeId(DaggerfallActorKinds.StaticNpc),
            HealthyMechanics(), new ActorPose(new WorldPoint(1F, 0F, 1F), 0F), "health")
            .Actor.Add(new ActorRenderComponent(ActorVisualSpec.DirectionalMobile(43, null) with { LookId = "npc-075" }));
        using Appearance figure = new(new AppearanceHandle(77), static () => { });
        RecordingFighters fighters = new() { Drawn = new(figure, 1F) };
        PresentationRecorder particles = PresentationRecorder.Create();
        DaggerfallSiteAppearance Game()
        {
            DaggerfallSiteAppearance game = new(content, graphics, MediaInputs(), definitions: TestPayload.Definitions);
            game.UseEffectArt(particles.Service, AnimationRecorder.Create().Service, art, () => true);
            game.UseEnemySplats(() => fighters, [DaggerfallSpectralParticles.Wisps, DaggerfallSpectralParticles.Motes]);
            game.AddActor(41, billboard.Standing((182, 17)), mobileId: 43);
            return game;
        }
        void Draw(DaggerfallSiteAppearance game, ulong step)
        {
            game.Advance(OuterUpdate(step));
            game.AppendActorFacts([], actors, DaggerfallPresentationObjectIds.ActiveLocationSlot);
        }

        DaggerfallSiteAppearance replaced = Game();
        Draw(replaced, 1);
        using DaggerfallSiteAppearance loaded = Game();
        Draw(loaded, 1);
        replaced.Dispose();
        Draw(loaded, 2);
        Assert.Equal(particles.Released, particles.Updated.Count);
    }

    /// <summary>
    /// Den #11224: an actor's refreshed sprite depicts the look its render component names, whoever admitted it: a
    /// definition actor admitted without one still draws its look's record, not its source sprite's replacement.
    /// </summary>
    [Fact]
    public void A_definition_actors_refreshed_sprite_depicts_its_look()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("refreshed/people/texture-182-record-000.png", Hash);
        content.Add("refreshed/cast/npc-022.png", Hash);
        content.Add("person.png", Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""
            {"artReplacements": {"images": [], "people": [
              {"replaces": {"archive": 182, "record": 0}, "path": "refreshed/people/texture-182-record-000.png",
               "byteLength": 1, "sha256": "0000000000000001000000000000000200000000000000030000000000000004", "width": 20, "height": 40,
               "frames": [{"x": 0, "y": 0, "width": 20, "height": 40}], "placement": {"size": {"width": 3, "height": 7}, "pivot": {"x": 0.5, "y": 0.4}, "foot": {"x": 0.45, "y": 0}}},
              {"assetId": "npc-022", "path": "refreshed/cast/npc-022.png",
               "byteLength": 1, "sha256": "0000000000000001000000000000000200000000000000030000000000000004", "width": 20, "height": 40,
               "frames": [{"x": 0, "y": 0, "width": 20, "height": 40}], "placement": {"size": {"width": 3, "height": 7}, "pivot": {"x": 0.5, "y": 0.4}, "foot": {"x": 0.45, "y": 0}}}]}}
            """), "test.art");
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using ActorsState actors = ActorsAt(new WorldPoint(0F, 0F, 0F));
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs());
        presentation.UseLooks(id => id == 42 ? "npc-022" : null);
        presentation.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, art, () => true);
        presentation.AddActor(42, billboard.Standing((182, 0)), mobileId: null);
        presentation.AddActor(43, billboard.Standing((182, 0)), mobileId: null);
        Assert.Contains("refreshed/cast/npc-022.png", graphics.OpenedResourcePaths);
        Assert.Contains("refreshed/people/texture-182-record-000.png", graphics.OpenedResourcePaths);
    }

    /// <summary>
    /// Den #12163: a person placed as a classic billboard, whom content names no look for, draws as the splat character that
    /// stands in for that billboard; one of another billboard has none, and one content gives a look keeps to its look.
    /// </summary>
    [Fact]
    public void A_person_without_a_look_draws_as_the_character_standing_in_for_its_billboard()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("person.png", Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""
            {"artReplacements": {"images": [], "splatEnemies": {"clips": {}, "joint": "pelvis", "producer": "test", "license": "test",
              "characters": {"npc-172": {"name": "Villager", "role": "static", "bindings": [], "bodies": {"hybrid": {"path": "a.glb", "byteLength": 1, "sha256": "HASH"}},
                "scenery": [{"archive": 182, "record": 35}, {"archive": 357, "record": 4}], "fits": {},
                "clips": {"idle": {"path": "idle.glb", "byteLength": 1, "sha256": "HASH"}}, "palette": []}}}}}
            """.Replace("HASH", "0000000000000001000000000000000200000000000000030000000000000004", StringComparison.Ordinal)), "test.art");
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using ActorsState actors = ActorsAt(new WorldPoint(0F, 0F, 0F));
        RecordingFighters people = new();
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs());
        presentation.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, art, () => true);
        presentation.UseEnemySplats(() => people, []);
        ActorVisualSpec[] placed = [ActorVisualSpec.Billboard(357, 4), ActorVisualSpec.Billboard(182, 0), ActorVisualSpec.Billboard(182, 35, "npc-022")];
        foreach ((ActorVisualSpec visual, int at) in placed.Select((visual, at) => (visual, at)))
        {
            actors.CreateActor(41 + at, new Rusty.Engine.Entities.EntityTypeId(DaggerfallActorKinds.StaticNpc), HealthyMechanics(),
                new ActorPose(new WorldPoint(1F + at, 0F, 1F), 0F), "health").Actor.Add(new ActorRenderComponent(visual));
            presentation.AddActor(41 + at, billboard.Standing((visual.Archive!.Value, visual.Record!.Value)));
        }

        presentation.AppendActorFacts([], actors, DaggerfallPresentationObjectIds.ActiveLocationSlot);
        Assert.Equal([":Idle", "npc-022:Idle", "npc-172:Idle"], people.Shown.Order(StringComparer.Ordinal));
    }

    private sealed class RecordingFighters : WorldRpg.Kit.Presentation.IEnemySplatCrowd
    {
        internal List<string> Shown { get; } = [];
        internal List<uint> Sequences { get; } = [];
        /// <summary>What every Show draws: null, the classic sprite.</summary>
        internal WorldRpg.Kit.Presentation.EnemySplatDrawn? Drawn { get; set; }
        public WorldRpg.Kit.Presentation.EnemySplatDrawn? Show(ulong id, long actor, int? mobileId, string? gender, string? lookId, ActorActivity activity, bool defeated, Color? tint, string? liveryKey)
        {
            Shown.Add($"{lookId}:{activity.Kind}");
            Sequences.Add(activity.Sequence);
            return Drawn;
        }
        public void Publishing() { }
        public void Settle() { }
        public void Advance(float seconds) { }
        public void Struck(long actor, Vector3 from) { }
        public void Hurt(long actor, Vector3 from, string? bone) { }
    }

    [Fact]
    public void A_standing_person_draws_refreshed_art_at_its_own_size_on_its_own_base_and_follows_the_art_choice()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("refreshed/people/texture-182-record-000.png", Hash);
        content.Add("person.png", Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""
            {"artReplacements": {"images": [], "people": [{"replaces": {"archive": 182, "record": 0}, "path": "refreshed/people/texture-182-record-000.png",
              "byteLength": 1, "sha256": "0000000000000001000000000000000200000000000000030000000000000004", "width": 20, "height": 40,
              "frames": [{"x": 0, "y": 0, "width": 20, "height": 40}], "placement": {"size": {"width": 3, "height": 7}, "pivot": {"x": 0.5, "y": 0.4}, "foot": {"x": 0.45, "y": 0}}}]}}
            """), "test.art");
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using ActorsState actors = ActorsAt(new WorldPoint(0F, 0F, 0F));
        const long person = 12;
        bool refreshed = false;
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs());
        presentation.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, art, () => refreshed);
        presentation.AddActor(person, billboard.Standing((182, 0)));

        // The refreshed person stands on its own base, beside the classic sprite this run draws.
        SpriteFromAtlasRequest drawn = Assert.Single(graphics.SpriteRequests, request => request.Size == new Vector2(3F, 7F));
        Assert.Equal(new Vector2(.45F, 0F), drawn.Pivot);
        Assert.Contains("refreshed/people/texture-182-record-000.png", graphics.OpenedResourcePaths);
        Appearance Chosen()
        {
            List<AppearanceFact> facts = [];
            presentation.AppendActorFacts(facts, actors, DaggerfallPresentationObjectIds.ActiveLocationSlot);
            return Assert.Single(facts).Appearance;
        }
        Appearance classic = Chosen();
        refreshed = true;
        Appearance replacement = Chosen();
        Assert.NotEqual(classic, replacement);
        refreshed = false;
        Assert.Equal(classic, Chosen());

        // A person admitted while refreshed art is drawn opens no classic sprite until classic art asks for it.
        int ClassicOpens() => graphics.OpenedResourcePaths.Count(path => path == "person.png");
        refreshed = true;
        presentation.RetireActor(person);
        int before = ClassicOpens();
        presentation.AddActor(person, billboard.Standing((182, 0)));
        Appearance refreshedOnly = Chosen();
        Assert.Equal(before, ClassicOpens());
        presentation.BuildClassic();
        Assert.Equal(before + 1, ClassicOpens());
        refreshed = false;
        Assert.NotEqual(refreshedOnly, Chosen());
    }

    [Fact]
    public void A_person_the_set_has_no_art_for_stays_classic_in_either_art_choice()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("person.png", Hash);
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""{"artReplacements": {"images": []}}"""), "test.art");
        NormalizedBillboardSprite billboard = new("person.png", Hash, 8, 8, [new NormalizedAtlasFrame(7, 0, 0, 8, 8)], 7, new Vector2(.5F, .5F), new Vector2(2F, 4F));
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs());
        presentation.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, art, () => true);
        int before = graphics.SpriteRequests.Count;
        presentation.AddActor(12, billboard.Standing((182, 0)));
        Assert.Equal(before + 1, graphics.SpriteRequests.Count);
    }

    [Fact]
    public void Normalized_actor_states_preserve_all_directional_sectors_and_select_an_explicit_sector()
    {
        DaggerfallSiteProfile inputs = ReadInputs(TestData.RepositoryRoot);
        NormalizedSpriteState state = inputs.ActorSprites.Values
            .SelectMany(sprite => sprite.States.Values)
            .First(value => value.Orientations.Count == 8);

        Assert.Equal(Enumerable.Range(0, 8), state.Orientations.Keys.OrderBy(key => key));
        foreach ((int sector, IReadOnlyList<uint> frames) in state.Orientations)
        {
            Assert.NotEmpty(frames);
            Assert.Equal(frames, state.SelectOrientation(sector));
        }

        NormalizedSpriteState sparse = new("idle", [10], 8F, true)
        {
            Orientations = new Dictionary<int, IReadOnlyList<uint>>
            {
                [0] = [10],
                [4] = [40],
            },
        };
        Assert.Equal([40u], sparse.SelectOrientation(4));
        Assert.Throws<InvalidOperationException>(() => sparse.SelectOrientation(1));
    }

    [Fact]
    public void Authored_actor_presentation_resolves_rest_state_and_effective_playback_without_mobile_specific_runtime_policy()
    {
        string root = TestData.RepositoryRoot;
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile ratInputs = ReadInputs(root);
        NormalizedActorSprite rat = SpriteFor(ratInputs, "rat");
        Assert.Equal("ratIdle", rat.PreferredRestState);

        NormalizedActorSprite imp = ratInputs.MobileSprites[definitions.Actors[new("imp")].MobileId!.Value];
        Assert.Equal("move", imp.PreferredRestState);
        Assert.Equal(10F, imp.States["move"].EffectiveFramesPerSecond);
        Assert.DoesNotContain("idle", imp.States.Keys);

        NormalizedActorSprite bat = ratInputs.MobileSprites[definitions.Actors[new("giant-bat")].MobileId!.Value];
        Assert.Equal("move", bat.PreferredRestState);
        Assert.Equal(10F, bat.States["move"].EffectiveFramesPerSecond);
        Assert.DoesNotContain("idle", bat.States.Keys);

        NormalizedActorSprite ordinary = SpriteFor(ratInputs, "skeletal-warrior");
        Assert.Equal("idle", ordinary.PreferredRestState);
        Assert.All(ordinary.States.Values, state => Assert.Equal(state.FramesPerSecond, state.EffectiveFramesPerSecond));
    }

    [Fact]
    public void Directional_sprite_sectors_follow_actor_heading_with_classic_octant_boundaries()
    {
        Assert.Equal(0, DaggerfallSiteAppearance.RelativeSector(0f, 0f, -1f));
        Assert.Equal(4, DaggerfallSiteAppearance.RelativeSector(0f, 0f, 1f));
        Assert.Equal(6, DaggerfallSiteAppearance.RelativeSector(0f, 1f, 0f));
        Assert.Equal(2, DaggerfallSiteAppearance.RelativeSector(0f, -1f, 0f));
        Assert.Equal(0, DaggerfallSiteAppearance.RelativeSector(MathF.PI / 2f, 1f, 0f));
        Assert.Equal(0, DaggerfallSiteAppearance.RelativeSector(0f, 0f, 0f));

        float twentyTwo = 22f * MathF.PI / 180f;
        float twentyThree = 23f * MathF.PI / 180f;
        float halfSector = MathF.PI / 8f;
        Assert.Equal(0, DaggerfallSiteAppearance.RelativeSector(0f, MathF.Sin(twentyTwo), -MathF.Cos(twentyTwo)));
        Assert.Equal(7, DaggerfallSiteAppearance.RelativeSector(0f, MathF.Sin(halfSector), -MathF.Cos(halfSector)));
        Assert.Equal(1, DaggerfallSiteAppearance.RelativeSector(0f, -MathF.Sin(halfSector), -MathF.Cos(halfSector)));
        Assert.Equal(7, DaggerfallSiteAppearance.RelativeSector(0f, MathF.Sin(twentyThree), -MathF.Cos(twentyThree)));
        Assert.Equal(1, DaggerfallSiteAppearance.RelativeSector(0f, -MathF.Sin(twentyThree), -MathF.Cos(twentyThree)));
    }

    /// <summary>Draws the actors after an outer update reaching <paramref name="step"/>, each sprite playing its actor's activity.</summary>
    private static void Draw(DaggerfallSiteAppearance presentation, ActorsState actors, ulong step)
    {
        presentation.Advance(OuterUpdate(step));
        presentation.AppendActorFacts([], actors, DaggerfallPresentationObjectIds.ActiveLocationSlot);
    }

    [Fact]
    public void An_enemy_moving_then_idle_plays_its_move_then_its_authored_preferred_rest_state()
    {
        List<string> releases = [];
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), new AppearanceFake(releases), MediaInputs(preferredRestState: "ratIdle"));
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));

        actors.Get(11).Activity.Rest(ActorActivityKind.Move, 1, 1);
        Draw(presentation, actors, 1);
        Assert.Equal("move", Visual(presentation).ActiveState!.Name);
        actors.Get(11).Activity.Rest(ActorActivityKind.Idle, 1, 2);
        Draw(presentation, actors, 2);

        Assert.Equal("ratIdle", Visual(presentation).ActiveState!.Name);
    }

    [Fact]
    public void Direction_change_maps_the_current_idle_and_attack_frame_without_recreating_playback()
    {
        List<string> releases = [];
        ContentFake content = MediaContent(releases);
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(content, appearance, MediaInputs(directional: true));
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));

        presentation.UpdateDirections(actors, new WorldPoint(0f, 0f, -1f));
        Assert.Equal(0u, appearance.SetFrameRequests.Last().FrameId);
        actors.Get(11).Activity.Start(ActorActivityKind.Strike, 1, 1, steps: 10);
        Draw(presentation, actors, 1);
        int playbackCount = appearance.PlaybackRequests.Count;
        appearance.AdvanceReceipts.Enqueue(new SpritePlaybackAdvanceResult(
            ReadOnlyMemory<SpritePlaybackMarkerCrossing>.Empty,
            new SpritePlaybackReadout(2, 0, SpritePlaybackState.Playing, 0d, 0, 1, false),
            true));
        presentation.Advance(OuterUpdate(2));
        presentation.UpdateDirections(actors, new WorldPoint(1f, 0f, 0f));

        Assert.Equal(playbackCount, appearance.PlaybackRequests.Count);
        Assert.Equal(3u, appearance.SetFrameRequests.Last().FrameId);
    }

    [Fact]
    public void Direction_change_skips_a_source_frame_absent_from_a_shorter_direction()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs(primaryFrames: [1], directional: true, shortAttackDirection: true));
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));

        actors.Get(11).Activity.Start(ActorActivityKind.Strike, 1, 1, steps: 10);
        Draw(presentation, actors, 1);
        appearance.AdvanceReceipts.Enqueue(new SpritePlaybackAdvanceResult(
            ReadOnlyMemory<SpritePlaybackMarkerCrossing>.Empty,
            new SpritePlaybackReadout(2, 0, SpritePlaybackState.Playing, 0d, 3, 1, false),
            true));
        presentation.Advance(OuterUpdate(2));
        int frameUpdates = appearance.SetFrameRequests.Count;
        presentation.UpdateDirections(actors, new WorldPoint(1f, 0f, 0f));

        Assert.Equal(frameUpdates, appearance.SetFrameRequests.Count);
    }

    [Fact]
    public void A_strike_plays_the_attack_sequence_its_activity_drew()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs());
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));

        actors.Get(11).Activity.Start(ActorActivityKind.Strike, 1, 1, steps: 10, variant: 1);
        Draw(presentation, actors, 1);
        Assert.Equal([3u], appearance.PlaybackRequests.Last().Frames.Span.ToArray().Select(frame => frame.FrameId));
        actors.Get(11).Activity.Start(ActorActivityKind.Strike, 1, 2, steps: 10, variant: 0);
        Draw(presentation, actors, 2);
        Assert.Equal([2u], appearance.PlaybackRequests.Last().Frames.Span.ToArray().Select(frame => frame.FrameId));
        // Drawn again on the same activity, the strike plays on.
        int playing = appearance.PlaybackRequests.Count;
        Draw(presentation, actors, 3);
        Assert.Equal(playing, appearance.PlaybackRequests.Count);
    }

    [Fact]
    public void A_shot_plays_its_published_ranged_state()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs(rangedFrames: [3, 2, 0, 0, 0, -1, 1, 1, 2, 3]));
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));

        actors.Get(11).Activity.Start(ActorActivityKind.Shoot, 1, 1, steps: 10);
        Draw(presentation, actors, 1);

        // The ranged sequence's authored frame order plays verbatim, and its marker step is the playback marker the donor
        // launches its missile on.
        Assert.Equal("rangedAttack1", Visual(presentation).ActiveState!.Name);
        SpritePlaybackCreateRequest request = appearance.PlaybackRequests.Last();
        Assert.Equal(new uint[] { 3, 2, 0, 0, 0, 1, 1, 2, 3 }, request.Frames.Span.ToArray().Select(frame => frame.FrameId).ToArray());
        Assert.Equal([new SpritePlaybackMarker(6, 5)], request.Markers.Span.ToArray());
    }

    /// <summary>
    /// Den #11473: a strike's classic frames play to its beats: the frames before the damage marker wind up, the coil holds
    /// the tell, the blow shows for the release so it lands as the blow does, and the rest recover.
    /// </summary>
    [Fact]
    public void A_strike_plays_its_classic_frames_to_its_beats()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs(primaryFrames: [0, 0, 0, -1, 1, 1], includeAlternate: false));
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));
        StrikeBeats beats = new(.6d, .2d, .1d, .4d);

        actors.Get(11).Activity.Start(ActorActivityKind.Strike, 1, 1, steps: 78, beats: beats);
        Draw(presentation, actors, 1);

        SpritePlaybackCreateRequest request = appearance.PlaybackRequests.Last();
        double[] shown = [.. request.Frames.Span.ToArray().Select(frame => frame.DurationSeconds)];
        Assert.Equal([.3d, .5d, .1d, .2d, .2d], shown.Select(seconds => Math.Round(seconds, 6)));
        Assert.Equal(beats.ImpactSeconds, shown.Take(3).Sum(), 9);
        Assert.Equal([new SpritePlaybackMarker(4, 3)], request.Markers.Span.ToArray());
    }

    /// <summary>
    /// A sequence without a marker strikes on its last frame; one marked after its first frame shows that frame until the
    /// blow; a beat timed at nothing passes its frame at once.
    /// </summary>
    [Theory]
    [InlineData(new[] { 0, 1 }, .6d, new[] { .8d, .5d })]
    [InlineData(new[] { 0, -1, 1 }, .6d, new[] { .9d, .4d })]
    [InlineData(new[] { 0, 1, 2 }, 0d, new[] { .001d, .2d, .5d })]
    public void Strike_frames_without_a_marker_or_wind_up_still_land_on_the_impact(int[] frames, double windUp, double[] expected)
    {
        double[] shown = DaggerfallStrikeFrames.Durations(frames, new StrikeBeats(windUp, .2d, .1d, .4d));
        Assert.Equal(expected, shown.Select(seconds => Math.Round(seconds, 6)));
    }

    [Fact]
    public void A_mobile_without_a_ranged_declaration_shoots_with_its_melee_pool()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs(primaryFrames: [0, -1, 1], includeAlternate: false));
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));

        actors.Get(11).Activity.Start(ActorActivityKind.Shoot, 1, 1, steps: 10);
        Draw(presentation, actors, 1);

        Assert.Equal("primaryAttack", Visual(presentation).ActiveState!.Name);
        SpritePlaybackCreateRequest request = appearance.PlaybackRequests.Last();
        Assert.Equal(new uint[] { 2, 3 }, request.Frames.Span.ToArray().Select(frame => frame.FrameId).ToArray());
        Assert.Equal([new SpritePlaybackMarker(2, 1)], request.Markers.Span.ToArray());
    }

    [Fact]
    public void Duplicate_attack_delivery_does_not_restart_playback_or_duplicate_tuned_audio()
    {
        List<string> releases = [];
        ContentFake content = MediaContent(releases);
        AppearanceFake appearance = new(releases);
        AudioRecorder audio = AudioRecorder.Create();
        DaggerfallPresentationAudioTuning tuning = new(.25F, 1.5F, .75F, 12F) { ContactPitch = 1.5F };
        using DaggerfallSiteAppearance presentation = new(content, appearance, MediaInputs(), audio.Service, tuning);
        EnemyAttackStartedFact hit = new(11, 12, true, 7, 9);

        presentation.React(hit);
        int playbackCount = appearance.PlaybackRequests.Count;
        presentation.React(hit);

        Assert.Equal(playbackCount, appearance.PlaybackRequests.Count);
        Assert.Empty(audio.Emits);
        AttackHitFact applied = new(11, 12, 3, 3, 0, true, 7, 9);
        presentation.React(applied);
        presentation.React(applied);
        AudioEmitRequest emitted = Assert.Single(audio.Emits);
        Assert.Equal(.25F, emitted.Descriptor.Volume);
        Assert.Equal(1.5F, emitted.Descriptor.Pitch);
        Assert.Equal(.75F, emitted.Descriptor.SpatialBlend);
        Assert.Equal(12F, emitted.Descriptor.MaxDistance);
        Assert.Equal(AudioRolloff.Linear, emitted.Descriptor.Rolloff);
        Assert.True(float.IsFinite(emitted.Descriptor.MaxDistance));
        Assert.True(emitted.Descriptor.MaxDistance > 0F);
    }

    [Fact]
    public void A_one_shot_returns_to_rest_by_its_activitys_length_not_by_its_sprites_playback()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs());
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));
        actors.Get(11).Activity.Start(ActorActivityKind.Strike, 1, 1, steps: 3);
        Draw(presentation, actors, 1);
        int striking = appearance.PlaybackRequests.Count;

        // The Engine reports the swing's frames done at once; the sprite holds its last until the strike's steps pass.
        appearance.AdvanceReceiptForAll = new SpritePlaybackAdvanceResult(
            ReadOnlyMemory<SpritePlaybackMarkerCrossing>.Empty,
            new SpritePlaybackReadout(2, 0, SpritePlaybackState.Completed, 0D, 0, 1, true),
            true);
        Draw(presentation, actors, 2);
        Draw(presentation, actors, 3);
        Assert.Equal(striking, appearance.PlaybackRequests.Count);

        Draw(presentation, actors, 4);
        Assert.Equal(striking + 1, appearance.PlaybackRequests.Count);
        Assert.Equal("idle", Visual(presentation).ActiveState!.Name);
    }

    [Fact]
    public void A_flinch_a_blow_holds_plays_its_hurt_frames_again_until_it_ends()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs());
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));
        actors.Get(11).Activity.Start(ActorActivityKind.Flinch, 1, 1, steps: 3);
        Draw(presentation, actors, 1);
        Assert.Equal("hurt", Visual(presentation).ActiveState!.Name);
        int flinching = appearance.PlaybackRequests.Count;

        appearance.AdvanceReceiptForAll = new SpritePlaybackAdvanceResult(
            ReadOnlyMemory<SpritePlaybackMarkerCrossing>.Empty,
            new SpritePlaybackReadout(1, 0, SpritePlaybackState.Completed, 0D, 0, 1, true),
            true);
        Draw(presentation, actors, 2);
        Assert.Equal((flinching + 1, "hurt"), (appearance.PlaybackRequests.Count, Visual(presentation).ActiveState!.Name));
        Draw(presentation, actors, 4);
        Assert.Equal("idle", Visual(presentation).ActiveState!.Name);
    }

    [Fact]
    public void Trailing_attack_marker_is_rejected_before_engine_playback_creation()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs(primaryFrames: [0, -1]));
        using ActorsState actors = ActorsWithNpc(11, HealthyMechanics(), new WorldPoint(0f, 0f, 0f));
        int before = appearance.PlaybackRequests.Count;
        actors.Get(11).Activity.Start(ActorActivityKind.Strike, 1, 1, steps: 3);

        Assert.Throws<InvalidOperationException>(() => Draw(presentation, actors, 1));
        Assert.Equal(before, appearance.PlaybackRequests.Count);
    }

    [Fact]
    public void Actor_atlas_frames_preserve_normalized_per_crop_world_geometry()
    {
        List<string> releases = [];
        AppearanceFake appearance = new(releases);
        IReadOnlyList<NormalizedAtlasFrame> crops =
        [
            new NormalizedAtlasFrame(0, 0, 0, 4, 8, new Vector2(1.5F, 3F)),
            new NormalizedAtlasFrame(1, 4, 0, 6, 12, new Vector2(2.25F, 4.5F)),
            new NormalizedAtlasFrame(2, 10, 0, 10, 5, new Vector2(3.75F, 1.875F)),
            new NormalizedAtlasFrame(3, 20, 0, 12, 16, new Vector2(4.5F, 6F)),
        ];
        using DaggerfallSiteAppearance presentation = new(MediaContent(releases), appearance, MediaInputs(actorFrames: crops));

        SpriteAtlasFrame[] frames = appearance.AtlasRequests.Single().Frames.Span.ToArray();
        Assert.All(frames, frame => Assert.True(frame.HasSize));
        Assert.Equal(crops.Select(crop => crop.DisplaySize), frames.Select(frame => (Vector2?)frame.Size));
        Assert.Equal(Vector2.One, appearance.SpriteRequests.Single().Size);
    }

    [Fact]
    public void Hit_variant_is_keyed_by_event_identity_and_can_select_beyond_the_first_classic_hit_clip()
    {
        List<string> releases = [];
        ContentFake content = MediaContent(releases);
        AttackHitFact hit = new(11, 12, 3, 3, 0, true, 8, 13) { Feedback = new(true, "swing") };
        AudioRecorder firstAudio = AudioRecorder.Create();
        AppearanceFake firstAppearance = new(releases);
        DaggerfallSiteProfile hitInputs = MediaInputs(includeAlternate: false);
        using (DaggerfallSiteAppearance first = new(content, firstAppearance, hitInputs, firstAudio.Service, random: KeyedRandomFake.Create(5).Service))
        {
            first.React(hit);
            AudioEmitRequest emitted = Assert.Single(firstAudio.Emits);
            Assert.Equal((ulong)6, emitted.Descriptor.Clip.Handle.Value);
        }

        // The clips an appearance opens are its own now, so closing it releases every one of them.
        Assert.Equal(hitInputs.Audio.Count, firstAudio.ReleasedClips);

        AudioRecorder secondAudio = AudioRecorder.Create();
        using (DaggerfallSiteAppearance second = new(content, new AppearanceFake(releases), MediaInputs(includeAlternate: false), secondAudio.Service, random: KeyedRandomFake.Create(5).Service))
        {
            second.React(hit);
        }

        Assert.Equal(firstAudio.Emits.Single().SignalId, secondAudio.Emits.Single().SignalId);
        Assert.Equal(firstAudio.Emits.Single().Descriptor.Clip.Handle, secondAudio.Emits.Single().Descriptor.Clip.Handle);
    }

    [Fact]
    public void Hit_variant_selection_uses_the_authored_contiguous_catalog_cardinality()
    {
        List<string> releases = [];
        ContentFake content = MediaContent(releases);
        AudioRecorder audio = AudioRecorder.Create();
        IReadOnlyList<NormalizedAudioClip> authoredAudio =
        [
            new NormalizedAudioClip("swing", "audio/swing.wav", Hash),
            new NormalizedAudioClip("hit1", "audio/hit.wav", Hash),
            new NormalizedAudioClip("hit2", "audio/hit2.wav", Hash),
        ];

        using DaggerfallSiteAppearance presentation = new(content, new AppearanceFake(releases), MediaInputs(includeAlternate: false, audio: authoredAudio), audio.Service, random: KeyedRandomFake.Create(2).Service);
        presentation.React(new AttackHitFact(11, 12, 1, 1, 0, true, 8, 13) { Feedback = new(true, "swing") });

        Assert.Equal((ulong)3, Assert.Single(audio.Emits).Descriptor.Clip.Handle.Value);
    }

    [Theory]
    [InlineData(DaggerfallActorIdentity.PlayerEntityId)]
    [InlineData(99L)]
    public void Classic_blood_effect_is_keyed_to_any_attacker_hit_and_retires_after_its_final_frame(long attacker)
    {
        List<string> releases = [];
        ContentFake content = MediaContent(releases);
        AppearanceFake appearance = new(releases);
        using DaggerfallSiteAppearance presentation = new(content, appearance, MediaInputs(classic: ClassicEffects()));
        WorldPoint targetPosition = new(7F, 2F, -3F);
        using ActorsState actors = ActorsAt(new WorldPoint(1F, 1F, 1F));
        presentation.Publish(actors);
        actors.Get(12).ApplyPose(new ActorPose(targetPosition, 0F));
        AttackHitFact hit = new(attacker, 12, 1, 1d, 0, false, 5, 8);

        presentation.React(hit, actors);
        presentation.React(hit, actors);

        Assert.Equal(2, appearance.PlaybackRequests.Count);
        Assert.Equal(1, EffectCount(presentation));
        Assert.Equal(targetPosition, Effect(presentation).Position);
        appearance.AdvanceReceipts.Enqueue(default);
        appearance.AdvanceReceipts.Enqueue(new SpritePlaybackAdvanceResult(default, new SpritePlaybackReadout(0, 0, SpritePlaybackState.Completed, 0D, 0, 1, true), true));
        presentation.Advance(OuterUpdate(1));
        Assert.Equal(1, EffectCount(presentation));
        appearance.AdvanceReceipts.Enqueue(default);
        appearance.AdvanceReceipts.Enqueue(new SpritePlaybackAdvanceResult(default, new SpritePlaybackReadout(0, 0, SpritePlaybackState.Completed, 0D, 0, 2, true), true));
        presentation.Advance(OuterUpdate(2));
        Assert.Equal(0, EffectCount(presentation));
    }

    [Fact]
    public void Classic_effect_atlas_frames_do_not_override_varied_authored_display_geometry()
    {
        Vector2[] expectedSizes = [new(.25F, .5F), new(.75F, .3F), new(.4F, .9F)];
        for (int ordinal = 0; ordinal < expectedSizes.Length; ordinal++)
        {
            List<string> releases = [];
            ContentFake content = MediaContent(releases);
            AppearanceFake appearance = new(releases);
            NormalizedClassicPresentation classic = ClassicEffects(expectedSizes);
            DaggerfallSiteProfile inputs = MediaInputs(classic: classic, spriteActorId: 12,
                feedback: new(0, "swing", "swing", "swing", false, ordinal));
            using DaggerfallSiteAppearance presentation = new(content, appearance, inputs, random: KeyedRandomFake.Create(2 - ordinal).Service);
            using ActorsState actors = ActorsAt(new WorldPoint(2F, 0F, 3F));

            presentation.React(new AttackHitFact(DaggerfallActorIdentity.PlayerEntityId, 12, 1, 1d, ordinal, false, 2, 3), actors);

            Assert.All(appearance.AtlasRequests.Last().Frames.Span.ToArray(), frame => Assert.False(frame.HasSize));
            Assert.Equal(expectedSizes[ordinal], appearance.SpriteRequests.Last().Size);
            presentation.Publish(actors);
            Assert.All(appearance.Snapshots.Last(), fact => Assert.InRange(fact.ObjectId, 1UL, (1UL << 53) - 1));
            Assert.Equal(appearance.Snapshots.Last().Count(), appearance.Snapshots.Last().Select(fact => fact.ObjectId).Distinct().Count());
        }
    }

}
