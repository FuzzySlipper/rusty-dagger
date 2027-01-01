using Rusty.Engine;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Den #11224: the factory gives an actor the look content names, an art record, and its own classic sprite; it never
/// chooses how the look is drawn. Only the documented fallback, a townsperson's race art, reads what kind of person it is.
/// </summary>
public sealed class ActorLookFactoryTests
{
    private static readonly DaggerfallDefinitions Definitions = TestPayload.Definitions;

    [Theory]
    [InlineData("hire-road-guard", "Male", "npc-470")]
    [InlineData("hire-road-guard", "Female", "npc-469")]
    [InlineData("hire-orc-sellsword", "Male", "npc-503")]
    [InlineData("hire-orc-sellsword", "Female", "npc-504")]
    public void A_registry_person_from_a_spec_with_a_look_wears_it_by_gender_over_its_own_billboard(string spec, string gender, string look)
    {
        ActorVisualSpec visual = Materialize(Npc(DaggerfallNpcKind.Static, gender), spec);
        Assert.Equal((ActorVisualKind.Billboard, (int?)210, (int?)4, look), (visual.Kind, visual.Archive, visual.Record, visual.LookId));
    }

    [Fact]
    public void Without_a_look_a_townsperson_wears_its_race_art_and_anyone_else_none()
    {
        DaggerfallNpc walker = Npc(DaggerfallNpcKind.Civilian, "Female");
        Assert.True(Definitions.Catalogs.TryGetRace("breton", out DaggerfallRaceDefinition breton));
        int archive = Assert.IsType<int>(breton.Townsperson("Female", walker.Appearance.NameSeed));
        ActorVisualSpec townsperson = Materialize(walker, spawnerId: null);
        Assert.Equal((ActorVisualKind.Billboard, (int?)210, $"npc-{archive}"), (townsperson.Kind, townsperson.Archive, townsperson.LookId));

        ActorVisualSpec guard = Materialize(Npc(DaggerfallNpcKind.Static, "Male"), "town-fighters-guild-member");
        Assert.Equal((ActorVisualKind.Billboard, (int?)210, (string?)null), (guard.Kind, guard.Archive, guard.LookId));
    }

    [Fact]
    public void A_spec_look_overrides_the_fallback_whatever_kind_of_person_wears_it()
    {
        ActorVisualSpec walker = Materialize(Npc(DaggerfallNpcKind.Civilian, "Male"), "hire-orc-sellsword");
        Assert.Equal("npc-503", walker.LookId);
    }

    [Fact]
    public void A_definition_actor_keeps_its_classic_sprite_and_takes_its_gendered_look_when_its_gender_resolves()
    {
        DaggerfallActorDefinition hire = Definitions.RequireActor(new DaggerfallActorId("hire-road-guard"));
        using ActorsState actors = new();
        DaggerfallMechanicsState mechanics = new();
        ActorState actor = DaggerfallActorFactory.CreateNonPlayerActor(actors, 4_000_101, hire,
            mechanics.CreateStats(hire, new DaggerfallVitalValues(30, 0, 0)), new ActorPose(new WorldPoint(0f, 0f, 0f), 0f));
        ActorRenderComponent render = actor.Actor.Get<ActorRenderComponent>();
        Assert.Equal((ActorVisualKind.Billboard, (string?)null), (render.Spec.Kind, render.Spec.LookId));

        Color livery = new(0.5F, 0.25F, 0.25F, 1F);
        render.SetVisual(render.Spec with { Tint = livery, LiveryKey = "test" });
        DaggerfallActorFactory.SetGender(actor.Actor, hire, "female");
        Assert.Equal("female", actor.Actor.Get<DaggerfallActorGender>().Value);
        Assert.Equal(("female", "npc-469", (Color?)livery, "test"), (render.Spec.Gender, render.Spec.LookId, render.Spec.Tint, render.Spec.LiveryKey));

        // A bound enemy draws as its own classic mobile and names no look, so its art finds it by mobile and gender.
        DaggerfallActorDefinition enemy = Definitions.Actors.Values.First(definition => definition.MobileId is not null && definition.Look is null);
        ActorVisualSpec bound = DaggerfallActorFactory.DefinitionVisual(enemy, "male");
        Assert.Equal((ActorVisualKind.DirectionalMobile, enemy.MobileId, "male", (string?)null), (bound.Kind, bound.MobileId, bound.Gender, bound.LookId));
    }

    private static ActorVisualSpec Materialize(DaggerfallNpc npc, string? spawnerId)
    {
        using ActorsState actors = new();
        ArchetypeProfile profile = DaggerfallActorFactory.ResolveNpcArchetype(Definitions, npc, spawnerId: spawnerId);
        ActorState actor = DaggerfallActorFactory.CreateCivilianActor(new DaggerfallMechanicsState(), actors, new InventoryStore(), npc,
            new ActorPose(new WorldPoint(0f, 0f, 0f), 0f), profile, Definitions, out _, spawnerId);
        return actor.Actor.Get<ActorRenderComponent>().Spec;
    }

    private static DaggerfallNpc Npc(DaggerfallNpcKind kind, string gender) => new(
        4_000_100,
        kind,
        "test/look",
        new DaggerfallNpcSite(17, "Daggerfall", string.Empty),
        new DaggerfallNpcAppearance("breton", gender, 210, 4, 3, 0),
        "person",
        ["talk"],
        DaggerfallNpcPresence.Active,
        null, null, null);
}
