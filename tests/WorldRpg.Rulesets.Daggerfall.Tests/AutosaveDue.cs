using WorldRpg.Kit;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>A save made due in a running session, for tests of the moments it waits in.</summary>
internal static class AutosaveDue
{
    /// <summary>Makes one due that nothing but a bad moment holds back.</summary>
    internal static void MakeDue(this DaggerfallSession session)
    {
        session.Autosaves.Passed(121);
        session.Autosaves.Ask(DaggerfallAutosave.Arriving);
    }

    /// <summary>The save that is due is held back by this moment and no other named before it, and nothing is captured.</summary>
    internal static void AssertWaits(this DaggerfallSession session, string moment)
    {
        Assert.Equal(moment, session.Autosaves.NotNow);
        Assert.Null(session.TakeAutosave());
    }

    /// <summary>The save that waited is made in the update given, once.</summary>
    internal static void AssertMadeOnce(this DaggerfallSession session, Action update)
    {
        update();
        Assert.Null(session.Autosaves.NotNow);
        SessionAutosave made = Assert.IsType<SessionAutosave>(session.TakeAutosave());
        Assert.Contains(DaggerfallAutosave.Arriving, made.Label);
        session.ReportAutosave(written: true);
        session.Autosaves.Passed(121);
        update();
        Assert.Null(session.TakeAutosave());
    }
}
