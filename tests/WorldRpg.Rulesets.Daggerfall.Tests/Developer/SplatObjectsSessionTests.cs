using System.Text;
using System.Text.Json.Nodes;
using Rusty.Engine;
using WorldRpg.Kit;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// A session's townspeople and its fighters and animals are drawn by two crowds, and an object may pass from one to the other
/// between two snapshots (#13099): the world stood still when a horse's object became a townswoman's.
/// </summary>
public sealed class SplatObjectsSessionTests
{
    [Fact]
    public void An_actor_drawn_as_a_fighter_is_drawn_as_a_townsperson_in_the_next_snapshot_and_as_a_fighter_again()
    {
        DaggerfallSplatEnemies enemies = DaggerfallEnemySplatSwitchTests.Art().SplatEnemies!;
        JsonNode section = JsonNode.Parse(File.ReadAllBytes(Path.Combine(TestData.RepositoryRoot,
            "content/worldrpg/packs/daggerfall.art-replacements/payload.json")))!["artReplacements"]!;
        DaggerfallArtReplacements art = DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes(
            $"{{\"artReplacements\": {{\"images\": [], \"livingShader\": {section["livingShader"]!.ToJsonString()}, \"splatPeople\": {section["splatPeople"]!.ToJsonString()}, \"splatEnemies\": {section["splatEnemies"]!.ToJsonString()}}}}}"),
            "daggerfall.art-replacements");
        using SanguineRoseSessionTests.Fixture f = new(
            prepareComposition: composition => composition with { ArtReplacements = art, Animations = Shipped(art) },
            prepareEngine: engine =>
            {
                engine.Animation.Clips = [.. DaggerfallEnemySplatSwitchTests.Clips(enemies)
                    .Concat(DaggerfallPeopleSwitchTests.Clips(art.SplatPeople!)).DistinctBy(clip => clip.Name)];
                engine.Animation.Joints = [.. DaggerfallEnemySplatSwitchTests.Skirted(enemies)
                    .Concat(DaggerfallPeopleSwitchTests.HitJoints(art.SplatPeople!)).DistinctBy(joint => joint.Id)];
            });
        long actor = f.Inputs.Project.Actors.Values.First().EntityId;
        ulong drawnAs = DaggerfallPresentationObjectIds.Gameplay(actor, "Actor");
        ActorRenderComponent render = f.Session.State.Actors.Get(actor).Actor.Get<ActorRenderComponent>();
        AnimationRecorder animation = f.Engine.Animation;

        Appearance? before = null;
        foreach (string look in new[] { "npc-457", "npc-501", "npc-458" })
        {
            render.SetVisual(render.Spec with { LookId = look });
            f.Update();
            AppearanceFact fact = Assert.Single(f.Appearance.Snapshots[^1], fact => fact.ObjectId == drawnAs);
            string body = art.SplatPeople!.Characters.TryGetValue(look, out DaggerfallSplatPerson? person)
                ? (person.Hybrid ?? person.Body!).Path : enemies.Characters[look].Bodies["hybrid"].Path;
            Assert.Contains(body, animation.OpenedPaths);
            Assert.True(animation.Created.Contains(fact.Appearance), $"{look} is published as its classic sprite. {string.Join(" | ", f.Engine.PublishedDiagnostics.TakeLast(4))}");
            Assert.NotSame(before, fact.Appearance);
            Assert.Same(fact.Appearance, animation.InstanceRequests.Last(request => request.ObjectId == drawnAs).Appearance);
            before = fact.Appearance;
        }
    }

    private static DaggerfallAnimations Shipped(DaggerfallArtReplacements art)
    {
        BundleContentFake service = new();
        service.Container(DaggerfallAnimations.ContainerName);
        foreach (DaggerfallArtFile clip in art.SplatEnemies!.Clips.Values.Concat(art.SplatEnemies.Characters.Values.SelectMany(enemy => enemy.Clips?.Values ?? []))
                     .Concat(art.SplatPeople!.Clips.Values).Concat(art.SplatPeople.Characters.Values.SelectMany(person => person.Clips?.Values ?? []))
                     .DistinctBy(clip => clip.Path))
            service.AddEntry(DaggerfallAnimations.ContainerName, clip.Path, clip.Sha256, 1,
                () => throw new InvalidOperationException("The recording animation service reads no clip pack's bytes."));
        return new(new ProductContent(Array.Empty<ProductContentFile>(), service).OpenContainer(DaggerfallAnimations.ContainerName));
    }
}
