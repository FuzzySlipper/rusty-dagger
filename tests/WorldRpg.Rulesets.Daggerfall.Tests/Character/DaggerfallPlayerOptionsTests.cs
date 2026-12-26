using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Tests.Shared;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallPlayerOptionsTests
{
    private readonly PlayerOptionsFake _engine = new();

    [Fact]
    public void Options_start_at_the_values_the_game_is_tuned_for()
    {
        using DaggerfallPlayerOptions options = new(_engine.Alone(), refreshedArt: true);
        Assert.False(options.ActionDrivenTime);
        Assert.False(options.Modesty);
        Assert.Equal(DaggerfallLampShadowChoice.Default, options.LampShadows);
        Assert.Equal((true, 1f), options.GroundCover);
        Assert.True(options.ExteriorExtrude);
        Assert.Equal((.6f, 1f), options.SurfaceRelief);
        Assert.True(options.InteriorExtrude);
        Assert.Equal(DaggerfallInteriorExtrudeTuning.Default, options.InteriorExtrudeTuning);
    }

    [Fact]
    public void A_choice_is_taken_in_once_and_outlives_the_session_that_offered_it()
    {
        using (DaggerfallPlayerOptions options = new(_engine.Alone(), refreshedArt: true))
        {
            Assert.False(options.Read());
            _engine.Choose("actionDrivenTime", "on");
            _engine.Choose("modesty", "on");
            _engine.Choose("lampShadows", "All");
            _engine.Choose("shadowSectors", "None");
            _engine.Choose("outdoorLampShadows", "on");
            _engine.Choose("groundCoverGrows", "off");
            _engine.Choose("groundCover", "170");
            _engine.Choose("exteriorExtrude", "off");
            _engine.Choose("surfaceRelief", "0");
            _engine.Choose("reliefDistance", "1975");
            _engine.Choose("interiorExtrude", "off");
            _engine.Choose("interiorExtrudeDepth", "140");
            _engine.Choose("interiorExtrudeCutoff", "45");
            _engine.Choose("interiorExtrudeDistance", "225");
            Assert.True(options.Read());
            Assert.False(options.Read());
        }

        using DaggerfallPlayerOptions next = new(_engine.Alone(), refreshedArt: true);
        Assert.True(next.ActionDrivenTime);
        Assert.True(next.Modesty);
        Assert.Equal(new DaggerfallLampShadowChoice(DaggerfallLampShadowLamps.All, DaggerfallLampShadowSectors.None, true), next.LampShadows);
        Assert.Equal((false, 1.7f), next.GroundCover);
        Assert.False(next.ExteriorExtrude);
        Assert.Equal((0f, 19.75f), next.SurfaceRelief);
        Assert.False(next.InteriorExtrude);
        Assert.Equal(new DaggerfallInteriorExtrudeTuning(1.4f, .45f, 2.25f), next.InteriorExtrudeTuning);
    }

    [Fact]
    public void Options_only_refreshed_art_can_show_are_offered_only_with_it()
    {
        string[] refreshed = ["groundCoverGrows", "groundCover", "exteriorExtrude", "surfaceRelief", "reliefDistance"];
        using (DaggerfallPlayerOptions classic = new(_engine.Alone(), refreshedArt: false))
            Assert.Empty(_engine.Declared.Intersect(refreshed));
        Assert.Empty(_engine.Declared);
        using DaggerfallPlayerOptions options = new(_engine.Alone(), refreshedArt: true);
        Assert.Equal(refreshed.Order(), _engine.Declared.Intersect(refreshed).Order());
    }

    [Fact]
    public void Every_sound_and_the_interface_size_are_offered_from_the_start()
    {
        using DaggerfallPlayerOptions options = new(_engine.Alone(), refreshedArt: false);
        Assert.Equal([PlayerOptionPart.Music, PlayerOptionPart.Ambience, PlayerOptionPart.Effects, PlayerOptionPart.InterfaceSounds, PlayerOptionPart.InterfaceSize], _engine.Parts);
    }
}
