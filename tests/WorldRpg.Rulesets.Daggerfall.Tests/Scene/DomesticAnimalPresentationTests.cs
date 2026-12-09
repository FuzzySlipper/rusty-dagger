using System.Numerics;
using System.Text;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Den #11344: a domestic animal's classic scenery flat (TEXTURE.201) draws, while refreshed art is drawn, as the animal's
/// splat character standing where the flat stands, on the open ground under it, resting in its idle, and as its flat when the
/// splat characters draw none.
/// </summary>
public sealed class DomesticAnimalPresentationTests
{
    [Fact]
    public void A_cows_flat_draws_as_her_splat_resting_on_its_floor_and_as_the_flat_without_one()
    {
        List<string> releases = []; var graphics = new AppearanceFake(releases);
        ContentFake content = MediaContent(releases);
        content.Add("cow.png", Hash);
        content.Add("well.png", Hash);
        // A cow's flat, its centre half a metre up, so it stands on the floor at 0; and a well, which is no animal.
        NormalizedBillboardSprite cow = new("cow.png", Hash, 8, 8, [new NormalizedAtlasFrame(0, 0, 0, 8, 8)], 0, new Vector2(.5F, .5F), new Vector2(2F, 1F));
        NormalizedBillboardSprite well = new("well.png", Hash, 8, 8, [new NormalizedAtlasFrame(0, 0, 0, 8, 8)], 0, new Vector2(.5F, .5F), new Vector2(1F, 1F));
        DaggerfallSiteDecoration placedCow = new("billboard/block/0/0/1", new WorldPoint(4F, .5F, 6F), false, cow, cow, (201, 3), (201, 3), Lamp: false);
        DaggerfallSiteDecoration placedWell = new("billboard/block/0/0/2", new WorldPoint(1F, .5F, 1F), false, well, well, (182, 0), (182, 0), Lamp: false);
        using Appearance figure = new(new AppearanceHandle(77), static () => { });
        RecordingAnimals animals = new() { Drawn = new(figure, 1.2F) };
        bool refreshed = true;
        using var presentation = new DaggerfallSiteAppearance(content, graphics, MediaInputs(decorations: [placedCow, placedWell]));
        presentation.UseEnemySplats(() => animals, [DaggerfallSpectralParticles.Wisps, DaggerfallSpectralParticles.Motes]);
        presentation.UseEffectArt(PresentationRecorder.Create().Service, AnimationRecorder.Create().Service, Art(), () => refreshed);

        List<AppearanceFact> facts = [];
        presentation.AppendLocationFacts(facts, DaggerfallPresentationObjectIds.ActiveLocationSlot);
        AppearanceFact drawn = Assert.Single(facts, fact => fact.Appearance == figure);
        Assert.Equal((new Vector3(4F, 0F, 6F), new Vector3(1.2F)), (drawn.Transform.Translation, drawn.Transform.Scale));
        // She stands on the open ground under her flat, a little above the floor her flat was sunk to...
        presentation.UseOpenGround(_ => .07F);
        List<AppearanceFact> grounded = [];
        presentation.AppendLocationFacts(grounded, DaggerfallPresentationObjectIds.ActiveLocationSlot);
        Assert.Equal(new Vector3(4F, .07F, 6F), Assert.Single(grounded, fact => fact.Appearance == figure).Transform.Translation);
        // ...but not on ground far from it, which is not the ground her flat was placed on.
        presentation.UseOpenGround(_ => 1F);
        grounded.Clear();
        presentation.AppendLocationFacts(grounded, DaggerfallPresentationObjectIds.ActiveLocationSlot);
        Assert.Equal(new Vector3(4F, 0F, 6F), Assert.Single(grounded, fact => fact.Appearance == figure).Transform.Translation);
        animals.Shown.RemoveRange(1, animals.Shown.Count - 1);

        // Only the cow is an animal; she rests in her idle.
        Assert.Equal(["creature-205:Idle"], animals.Shown);
        int drawnFacts = facts.Count;

        // The splat characters draw none (they are off): she draws as her flat, in her place.
        animals.Drawn = null;
        facts.Clear();
        presentation.AppendLocationFacts(facts, DaggerfallPresentationObjectIds.ActiveLocationSlot);
        Assert.Equal(drawnFacts, facts.Count);
        Assert.Equal(drawn.ObjectId, Assert.Single(facts, fact => fact.Transform.Translation == new Vector3(4F, .5F, 6F)).ObjectId);
        Assert.DoesNotContain(facts, fact => fact.Appearance == figure);

        // Classic art draws the flat and asks for no animal.
        animals.Shown.Clear();
        refreshed = false;
        facts.Clear();
        presentation.AppendLocationFacts(facts, DaggerfallPresentationObjectIds.ActiveLocationSlot);
        Assert.Empty(animals.Shown);
        Assert.Equal(drawnFacts, facts.Count);
    }

    private static DaggerfallArtReplacements Art() => DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes("""
        {"artReplacements": {"images": [], "splatEnemies": {"clips": {}, "joint": "pelvis", "producer": "test", "license": "test",
          "characters": {"creature-205": {"name": "Cow", "role": "animal", "bindings": [],
            "bodies": {"gaussians": {"path": "splat-enemies/creature-205.glb", "byteLength": 1, "sha256": "HASH"}},
            "scenery": [{"archive": 201, "record": 3}, {"archive": 201, "record": 4}], "fits": {},
            "clips": {"idle": {"path": "splat-enemies/creature-205/idle.glb", "byteLength": 1, "sha256": "HASH"}}, "palette": []}}}}}
        """.Replace("HASH", "0000000000000001000000000000000200000000000000030000000000000004", StringComparison.Ordinal)), "test.art");

    private sealed class RecordingAnimals : IEnemySplatCrowd
    {
        internal List<string> Shown { get; } = [];
        internal EnemySplatDrawn? Drawn { get; set; }
        public EnemySplatDrawn? Show(ulong id, long actor, int? mobileId, string? gender, string? lookId, ActorActivity activity, bool defeated, Color? tint, string? liveryKey)
        {
            Shown.Add($"{lookId}:{activity.Kind}");
            return Drawn;
        }
        public void Publishing() { }
        public void Struck(long actor, System.Numerics.Vector3 from) { }
        public void Hurt(long actor, System.Numerics.Vector3 from, string? bone) { }
        public void Settle() { }
        public void Advance(float seconds) { }
    }
}
