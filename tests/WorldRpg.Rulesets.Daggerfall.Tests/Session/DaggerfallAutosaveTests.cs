using WorldRpg.Kit;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>When the game saves itself, with no session: what is due, what waits, and what the player hears.</summary>
public sealed class DaggerfallAutosaveTests
{
    private readonly List<string> _said = [];
    private bool _on = true, _bad, _refuses;
    private int _captures;
    private readonly DaggerfallAutosave _autosave;

    public DaggerfallAutosaveTests() => _autosave = new(DaggerfallAutosaveTuning.Default, () => _on, () =>
    {
        _captures++;
        if (_refuses) throw new ArgumentException("The game stands nowhere.");
        return (new RulesetSavePayload(new("test"), [(byte)_captures]), new SaveDescription("Hero", 1, "Town", "Day", 0));
    }, [("a bad moment", () => _bad)], _said.Add);

    [Fact]
    public void Ten_minutes_of_play_make_one_and_the_next_ten_another()
    {
        Assert.Null(Play(599));
        Assert.Equal("Autosave while playing", Play(2)?.Label);
        _autosave.Ended(true);
        Assert.Null(Play(590));
        Assert.NotNull(Play(11));
    }

    [Fact]
    public void Reasons_that_come_soon_after_a_save_or_in_a_bad_moment_wait_and_make_one_save_together()
    {
        _autosave.Ask(DaggerfallAutosave.Arriving);
        Assert.Null(Play(119));
        _bad = true;
        _autosave.Ask(DaggerfallAutosave.Dungeon);
        Assert.Null(Play(60));
        Assert.Equal(0, _captures);
        _bad = false;
        Assert.Equal("Autosave after a journey, at a dungeon's door", Play(0)?.Label);
        _autosave.Ended(true);
        Assert.Null(Play(200));
    }

    [Fact]
    public void Before_a_rest_it_is_taken_at_once_or_not_at_all()
    {
        _ = Play(121);
        _bad = true;
        _autosave.Before(DaggerfallAutosave.Rest);
        _bad = false;
        Assert.Null(Play(1));
        _autosave.Before(DaggerfallAutosave.Rest);
        Assert.Equal(1, _captures);
        Assert.Equal("Autosave before a rest", _autosave.Fetch()?.Label);
    }

    [Fact]
    public void A_save_by_hand_leaves_nothing_due()
    {
        _autosave.Ask(DaggerfallAutosave.Arriving);
        _autosave.SavedByHand();
        Assert.Null(Play(300));
    }

    [Fact]
    public void One_that_could_not_be_written_is_told_once_and_due_again_and_quitting_asks_until_one_works()
    {
        Assert.NotNull(Play(601));
        Assert.True(_autosave.Shows);
        _autosave.Ended(false);
        Assert.False(_autosave.Shows);
        Assert.False(_autosave.SavesOnQuitting);
        Assert.Null(_autosave.OnQuitting());
        Assert.NotNull(Play(121));
        _autosave.Ended(false);
        Assert.Single(_said);
        Assert.NotNull(Play(121));
        _autosave.Ended(true);
        Assert.True(_autosave.SavesOnQuitting);
    }

    [Fact]
    public void One_that_could_not_be_taken_goes_the_way_of_one_that_could_not_be_written()
    {
        _refuses = true;
        SessionAutosave refused = Assert.IsType<SessionAutosave>(Play(601));
        Assert.Null(refused.Payload);
        Assert.Contains("The game stands nowhere.", refused.Refusal);
        Assert.False(_autosave.Shows);
        _autosave.Ended(false);
        Assert.False(_autosave.SavesOnQuitting);
        Assert.Null(Play(119));
        Assert.Equal(1, _captures);
        Assert.NotNull(Play(2)?.Refusal);
        _autosave.Ended(false);
        Assert.Single(_said);
        _refuses = false;
        Assert.NotNull(Play(121)?.Payload);
        _autosave.Ended(true);
        Assert.True(_autosave.SavesOnQuitting);
        _refuses = true;
        Assert.NotNull(_autosave.OnQuitting()?.Refusal);
    }

    [Fact]
    public void Quitting_saves_however_fresh_the_last_one_is_but_not_in_a_bad_moment_nor_switched_off()
    {
        Assert.NotNull(Play(601));
        _autosave.Ended(true);
        Assert.Equal("Autosave on quitting", _autosave.OnQuitting()?.Label);
        _autosave.Ended(true);
        _bad = true;
        Assert.False(_autosave.SavesOnQuitting);
        Assert.Null(_autosave.OnQuitting());
        (_bad, _on) = (false, false);
        Assert.False(_autosave.SavesOnQuitting);
        Assert.Null(_autosave.OnQuitting());
        Assert.Null(Play(2000));
    }

    private SessionAutosave? Play(double seconds)
    {
        _autosave.Passed(seconds);
        _autosave.Look(.1);
        return _autosave.Fetch();
    }
}
