using Rusty.Engine.Mechanics;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>Corpse handling (#11351): the area's limit on bodies drawn as characters, and bodies leaving with their area.</summary>
public sealed class CorpseRestTests
{
    [Fact]
    public void Past_the_limit_the_oldest_bodies_rest_holding_their_items_and_empty_ones_nothing_keeps_are_removed()
    {
        DaggerfallBody[] bodies =
        [
            new(10, 5, Empty: false, Kept: false),
            new(11, 1, Empty: true, Kept: false),
            new(12, 2, Empty: true, Kept: true),
            new(13, 9, Empty: true, Kept: false),
            new(14, 3, Empty: false, Kept: false),
        ];
        Assert.Equal(
            [(11L, DaggerfallBodyRest.Removed), (12L, DaggerfallBodyRest.Container), (14L, DaggerfallBodyRest.Container)],
            DaggerfallCorpseRest.PastLimit(bodies, 2));
        Assert.Empty(DaggerfallCorpseRest.PastLimit(bodies, 5));
        Assert.Equal(5, DaggerfallCorpseRest.PastLimit(bodies, 0).Count);
        Assert.Throws<ArgumentException>(() => new DaggerfallCorpseTuning(-1).Validate());
        Assert.Equal(8, DaggerfallTuning.Defaults.Corpses.CharacterLimit);
    }

    [Fact]
    public void A_body_with_no_container_is_empty_without_reading_one()
    {
        // A creature with nothing to loot registers no container; reading one would fault the update.
        DaggerfallBody rat = DaggerfallCorpseRest.Body(7, 3, registered: false, () => throw new InvalidOperationException("not registered"), kept: false);
        Assert.True(rat.Empty);
    }

    [Fact]
    public void A_body_left_behind_comes_back_resting_with_its_items_and_stays_so_through_a_save_and_reload()
    {
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSiteProfile source = ReadInputs(TestData.RepositoryRoot);
        DaggerfallSiteProfile destination = Assembled(DaggerfallWorldProfileIds.Dungeon(CastleNecromoghan));
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, source);
        PopulateContent(content, destination);
        SpatialFake spatial = SpatialFake.Create(source.Geometry.Spatial[0].Sha256, releases);
        EngineContextFake engine = EngineContextFake.Create(content, spatial.Service, new AppearanceFake(releases));
        using DaggerfallSession session = DaggerfallSession.StartNew(engine.Context, new(definitions, source, DaggerfallTuning.Defaults));
        session.AdmitSiteProfiles(new DaggerfallSiteProfiles([source, destination]));
        long body = HoldActor(1);
        session.State.Actors.Get(body).Stats.GetTrack(Rusty.Engine.Mechanics.TrackId.Parse("health")).SetCurrent(1, clamp: true);
        session.State.Actors.Player.Stats.GetStat(StatId.Parse("strength")).BaseValue = 60;
        session.Strike(new ExplicitMeleeRequest(1, body, 1, 1, .125));
        int items = session.State.Containers.Read(session.Corpses[body].Owner).Stacks.Count;
        ulong container = session.Corpses[body].ContainerIdentity.Value;
        // In its area, the body is not resting.
        Assert.False(Assert.Single(DaggerfallSavePayload.Read(session.CaptureSave()).Corpses, corpse => corpse.ActorId == body).Rested);

        Assert.True(session.TryTransitionTo(destination.ProfileKey));
        DaggerfallCorpseSave left = Assert.Single(session.Sites.Deltas.Values.SelectMany(delta => delta.Corpses), corpse => corpse.ActorId == body);
        Assert.True(left.Rested);
        Assert.Null(left.Lay);

        Assert.True(session.TryTransitionTo(source.ProfileKey));
        Assert.True(session.State.Actors.Get(body).Actor.Has<DaggerfallRestedBody>());
        Assert.Equal(items, session.State.Containers.Read(session.Corpses[body].Owner).Stacks.Count);
        Assert.Equal(container, session.Corpses[body].ContainerIdentity.Value);
        DaggerfallCorpseSave back = Assert.Single(DaggerfallSavePayload.Read(session.CaptureSave()).Corpses, corpse => corpse.ActorId == body);
        Assert.True(back.Rested);
    }
}
