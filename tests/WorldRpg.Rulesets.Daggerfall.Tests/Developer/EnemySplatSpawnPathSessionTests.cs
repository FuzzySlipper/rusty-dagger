using System.Text.Json.Nodes;
using Rusty.Engine;
using WorldRpg.Kit;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Each path that spawns an enemy in a running session, with the art set's splat enemies and their clips installed, publishes
/// its enemies drawn as their splat characters in their hybrid bodies (#11410): Privateer's Hold's fixed placements and its
/// population markers (rolled on the dungeon encounter tables) as the dungeon is entered, a quest's foe as its quest creates
/// it, and the combat test's opening foes as the nearby spawn brings them (as world.spawn does).
/// </summary>
public sealed class EnemySplatSpawnPathSessionTests
{
    [Fact]
    public void Each_spawn_path_publishes_its_enemies_as_their_splat_characters_in_their_hybrid_bodies()
    {
        DaggerfallArtReplacements art = DaggerfallEnemySplatSwitchTests.Art();
        DaggerfallSplatEnemies enemies = art.SplatEnemies!;
        DaggerfallDefinitions definitions = QuestWorldAdmissionTests.Definitions(
            actions: ["create foe _enemy_ every 1 minutes 1 times with 100% success msg 100"], messages: ["An enemy arrives."]);
        using SanguineRoseSessionTests.Fixture f = new(definitions: definitions,
            prepareComposition: composition => composition with { ArtReplacements = art, Animations = DaggerfallEnemySplatSwitchTests.Shipped(enemies) },
            prepareEngine: engine =>
            {
                engine.Animation.Clips = DaggerfallEnemySplatSwitchTests.Clips(enemies);
                engine.Animation.Joints = DaggerfallEnemySplatSwitchTests.Skirted(enemies);
            });
        DaggerfallSession session = f.Session;
        long[] placed = [.. f.Inputs.Project.Actors.Values.Select(actor => actor.EntityId)];
        long[] populated = [.. session.DynamicActors.Keys];

        // The quest's foe, a giant rat, arrives as its quest creates it.
        DaggerfallSiteRecord site = definitions.Locations.Records.Single(value => value.Id == f.Inputs.Site);
        session.State.Quests.Start(new("spawn", "world-test.txt", "world-test", DaggerfallQuestLifecycle.Active, null,
            [new("location", DaggerfallQuestResourceBinding.Place(new(site.Region, site.Index)) with { PlaceSelection = new(f.Inputs.ProfileKind, site.MapId) })], []));
        DaggerfallCalendar start = DaggerfallCalendar.Start;
        session.State.Quests.Advance(session.State.Variables, start);
        session.State.Quests.Advance(session.State.Variables, DaggerfallCalendar.FromAbsoluteSeconds(start.ToAbsoluteSeconds() + 60));
        long[] questFoes = [.. session.State.Quests.Capture().Instances.Single().Resources.Single(value => value.SelectedFoe is not null).Binding.ActorIds];

        // The combat test's opening foes, brought in close by the nearby spawn.
        JsonNode combatStart = JsonNode.Parse(File.ReadAllBytes(TestData.PackPayload("daggerfall.combat-start")))!;
        long[] opening = [.. combatStart["foes"]!["actors"]!.AsArray().SelectMany(actor =>
        {
            HashSet<long> before = [.. session.DynamicActors.Keys];
            Assert.True(session.Commands<IDeveloperPlacementCommands>().Spawn(actor!.GetValue<string>(), 1, 5).Succeeded);
            return session.DynamicActors.Keys.Where(id => !before.Contains(id));
        })];
        f.Update();

        AppearanceFact[] snapshot = f.Appearance.Snapshots[^1];
        foreach ((string path, long[] actors) in new[] { ("dungeon placements", placed), ("dungeon population", populated), ("quest foes", questFoes), ("combat test", opening) })
        {
            Assert.NotEmpty(actors);
            foreach (long id in actors)
            {
                ActorVisualSpec visual = session.State.Actors.Get(id).Actor.Get<ActorRenderComponent>().Spec;
                string character = Assert.IsType<string>(visual.LookId ?? enemies.Resolve(visual.MobileId!.Value, visual.Gender));
                AppearanceFact fact = Assert.Single(snapshot, fact => fact.ObjectId == DaggerfallPresentationObjectIds.Gameplay(id, "Actor"));
                Assert.True(f.Engine.Animation.Created.Contains(fact.Appearance),
                    $"{path}: {session.DefinitionsByActor[id].Id.Value} ({character}) is published as its classic sprite");
                Assert.Contains(enemies.Characters[character].Bodies["hybrid"].Path, f.Engine.Animation.OpenedPaths);
            }
        }
    }
}
