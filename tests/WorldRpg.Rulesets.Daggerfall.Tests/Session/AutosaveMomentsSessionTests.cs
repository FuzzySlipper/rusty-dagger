using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The moments a running session does not save itself in: a save that is due waits through each and is made once after it.
/// Arrest, court, sentence and prison are in <see cref="LawSessionTests"/>.
/// </summary>
public sealed class AutosaveMomentsSessionTests
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    [Fact]
    public void A_game_that_cannot_be_taken_as_it_stands_plays_on_and_says_so_once()
    {
        // Standing in Privateer's Hold with Charing as its site, which play never comes to and no save takes.
        DaggerfallSavePayload saved = CapturedSave(TestData.RepositoryRoot) with
        {
            Site = new DaggerfallSiteSave(new DaggerfallSiteIdSave(17, 4), null, []),
        };
        DaggerfallSiteProfile inputs = ReadInputs(TestData.RepositoryRoot);
        List<string> releases = [];
        ContentFake content = new(releases);
        PopulateContent(content, inputs);
        EngineContextFake engine = EngineContextFake.Create(content, SpatialFake.Create(releases).Service, new AppearanceFake(releases));
        ResolvedCompositionIdentity identity = TestSessions.Resolve(FullContent(TestData.RepositoryRoot), new GameBundleId("daggerfall.classic")).RequireComposition().Identity;
        using DaggerfallSession session = DaggerfallSession.Restore(engine.Context,
            new(TestPayload.Definitions, inputs, DaggerfallTuning.Defaults, identity), DaggerfallSavePayload.Encode(saved));
        Assert.Throws<ArgumentException>(() => session.CaptureSave());

        ulong step = 0;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            session.MakeDue();
            session.Update(new ProductUpdate(OuterUpdate(++step), []));
            Assert.Contains("must belong to the saved active site", session.TakeAutosave()?.Refusal);
            session.ReportAutosave(written: false);
            session.Update(new ProductUpdate(OuterUpdate(++step), []));
            Assert.Null(session.TakeAutosave());
        }
        Assert.Single(session.Presentation.Messages, message => message.Contains("couldn't save itself", StringComparison.Ordinal));
        Assert.Null(session.TakeQuittingSave());
    }

    [Fact]
    public void Not_while_falling()
    {
        using AssembledWorldRun run = Start();
        DaggerfallSession session = run.Session;
        CharacterMotion standing = session.State.PlayerControl.Motion;
        session.State.PlayerControl.Motion = standing with { Grounded = false };
        session.MakeDue();
        run.Hold();
        session.AssertWaits("falling");
        session.State.PlayerControl.Motion = standing with { Grounded = true };
        session.AssertMadeOnce(run.Hold);
    }

    [Fact]
    public void Not_while_a_spell_is_in_the_air()
    {
        using AssembledWorldRun run = Start();
        DaggerfallSession session = run.Session;
        Track magicka = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("magicka"));
        magicka.Maximum.BaseValue = 10000;
        magicka.SetCurrent(10000);
        session.State.Character.LearnSpell("spell.007");
        Assert.Equal(DaggerfallCastOutcome.Ready, session.SpellRelease.ReadyPlayerSpell("spell.007").Outcome);
        DaggerfallLiveSpell spell = session.SpellRelease.ReleaseReadySpell(1, Vector3.UnitZ).Bundle!;
        Assert.False(spell.Delivered);
        session.MakeDue();
        run.Hold();
        session.AssertWaits("a spell or a shot in the air");
        _ = session.Casting.Deliver(spell, []);
        session.AssertMadeOnce(run.Hold);
    }

    [Fact]
    public void Not_while_an_arrow_is_in_the_air()
    {
        // At nobody in reach, so no fight comes of it.
        using NewGameBowSessionTests.Fixture f = new(TestPayload.Definitions.Actions["bow-shot"].Reach!.Value + 1);
        f.Loose();
        for (int step = 0; step < 240 && f.Game.Autosaves.NotNow is null; step++) f.Advance();
        f.Game.MakeDue();
        f.Advance();
        f.Game.AssertWaits("a spell or a shot in the air");
        for (int step = 0; step < 600 && f.Game.Autosaves.NotNow is not null; step++)
        {
            Assert.Null(f.Game.TakeAutosave());
            f.Advance();
        }
        f.Game.AssertMadeOnce(() => f.Advance());
    }

    [Fact]
    public void Not_once_the_player_is_dead()
    {
        using AssembledWorldRun run = Start();
        run.Session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0);
        run.Session.MakeDue();
        run.Hold();
        run.Session.AssertWaits("dead");
        run.Session.ApplyProductMode(ProductMode.Dead);
        for (int step = 0; step < 5; step++) run.Step();
        run.Session.AssertWaits("not playing");
        Assert.Null(run.Session.TakeQuittingSave());
    }

    [Fact]
    public void Not_while_the_way_into_a_dungeon_loads()
    {
        using AssembledWorldRun run = Start(loadingScreen: true);
        DaggerfallSession session = run.Session;
        DaggerfallWorldProfileKey dungeon = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
        (DaggerfallSitePortal entrance, _, EntityId entity) = Assert.Single(session.Sites.Projection.Portals.All,
            portal => portal.Portal.DestinationLogicalProfile == dungeon.LogicalId);
        session.MakeDue();
        run.Use(entrance, entity);
        Assert.True(run.Loading!.IsLoading);
        session.AssertWaits("loading");
        run.FinishLoading();
        Assert.Equal(dungeon, session.Sites.ActiveProfile);
        session.AssertMadeOnce(run.Step);
    }

    [Fact]
    public void Not_while_talking()
    {
        using AssembledWorldRun run = Start();
        DaggerfallSession session = run.Session;
        DaggerfallActivationTarget target = session.Dialogue.NpcTargets().First();
        session.State.PlayerControl.MoveTo(target.Position.ToVector() + Vector3.UnitZ);
        Assert.True(session.Dialogue.ActivateNpc(new(false, target)).Applied);
        session.MakeDue();
        run.Hold();
        session.AssertWaits("talking");
        session.Dialogue.Close();
        session.AssertMadeOnce(run.Hold);
    }

    [Fact]
    public void Not_while_a_foe_is_after_the_player()
    {
        using AssembledWorldRun run = Start();
        DaggerfallSession session = run.Session;
        WorldPoint player = session.State.PlayerControl.Position!.Value;
        long rat = session.SpawnActor("rat", new(player with { Z = player.Z + 6 }, 0));
        run.SeeEverything();
        for (int step = 0; step < 120 && session.Autosaves.NotNow is null; step++) run.Step();
        session.MakeDue();
        run.Hold();
        session.AssertWaits("a fight");
        session.State.Actors.Get(rat).Stats.GetTrack(TrackId.Parse("health")).SetCurrent(0);
        session.AssertMadeOnce(run.Hold);
    }

    private static AssembledWorldRun Start(bool loadingScreen = false)
    {
        AssembledWorldRun run = Shared.Value.Start(PrivateersHold, loadingScreen: loadingScreen);
        run.Session.ApplyProductMode(ProductMode.Playing);
        run.Step();
        Assert.Null(run.Session.Autosaves.NotNow);
        return run;
    }
}
