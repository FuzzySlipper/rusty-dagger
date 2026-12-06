using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallDeathPresentationTests
{
    [Fact]
    public void Death_enters_once_and_publishes_supported_effects_and_choices()
    {
        DaggerfallDeathPresentation presentation = new(fadeSeconds: 0d);

        Assert.False(presentation.View.Active);
        Assert.True(presentation.Enter());
        DaggerfallDeathView view = presentation.View;

        Assert.True(view.Active);
        Assert.Equal("screen.death", view.Screen);
        Assert.True(view.ControlsSuppressed);
        Assert.Equal(DaggerfallDeathCameraEffect.Fall, view.CameraEffect);
        Assert.Equal(DaggerfallDeathFadeEffect.ToBlack, view.FadeEffect);
        Assert.Equal(DaggerfallDeathAudioCue.PlayerDeath, view.AudioCue);
        Assert.Equal(3, view.Choices.Count);
        Assert.True(view.Choices.Single(choice => choice.Id == DaggerfallDeathChoiceId.NewGame).Available);
        Assert.False(view.Choices.Single(choice => choice.Id == DaggerfallDeathChoiceId.LoadGame).Available);
        Assert.True(view.Choices.Single(choice => choice.Id == DaggerfallDeathChoiceId.QuitToTitle).Available);

        ulong revision = view.Revision;
        Assert.False(presentation.Enter());
        Assert.Equal(revision, presentation.View.Revision);
    }

    [Fact]
    public void Death_fades_to_black_on_admitted_seconds_while_the_camera_falls_and_only_then_opens_its_choices()
    {
        DaggerfallDeathPresentation presentation = new(fadeSeconds: 2d);
        Assert.Equal(0d, presentation.Fade);
        Assert.False(presentation.Advance(1d), "Nothing fades before death.");

        Assert.True(presentation.Enter());
        Assert.Equal(0d, presentation.View.Fade);
        Assert.Equal(0f, presentation.CameraDrop);
        Assert.All(presentation.View.Choices, choice => Assert.False(choice.Available));
        Assert.False(presentation.TrySelect(DaggerfallDeathPresentation.NewGameAction, out _), "No choice is taken over the fall.");
        Assert.False(presentation.Advance(0d), "A held update moves nothing.");

        Assert.True(presentation.Advance(.5d));
        Assert.Equal(.25d, presentation.View.Fade, 6);
        Assert.Equal(.25f, presentation.CameraDrop, 4);   // half-way down the fall, gathering speed
        Assert.True(presentation.Advance(.5d));
        Assert.Equal(.5d, presentation.View.Fade, 6);
        Assert.Equal(1f, presentation.CameraDrop);        // on the floor by the fade's half
        ulong revision = presentation.View.Revision;
        Assert.All(presentation.View.Choices.Where(choice => choice.Id != DaggerfallDeathChoiceId.LoadGame), choice => Assert.False(choice.Available));

        Assert.True(presentation.Advance(1.25d));
        Assert.Equal(1d, presentation.View.Fade);
        Assert.NotEqual(revision, presentation.View.Revision);
        Assert.False(presentation.Advance(1d), "A finished fade stays black.");
        Assert.True(presentation.View.Choices.Single(choice => choice.Id == DaggerfallDeathChoiceId.NewGame).Available);
        Assert.True(presentation.TrySelect(DaggerfallDeathPresentation.NewGameAction, out DaggerfallDeathChoiceId chosen));
        Assert.Equal(DaggerfallDeathChoiceId.NewGame, chosen);

        // The next session's death fades again from the start.
        presentation.Clear();
        Assert.Equal(0d, presentation.View.Fade);
        Assert.True(presentation.Enter());
        Assert.Equal(0d, presentation.View.Fade);
    }

    [Fact]
    public void Load_requires_a_real_slot_and_one_selected_choice_is_latched()
    {
        DaggerfallDeathPresentation presentation = new(fadeSeconds: 0d);
        presentation.Enter();

        Assert.False(presentation.TrySelect(DaggerfallDeathPresentation.LoadGameAction, out _));
        presentation.SetLoadAvailable(true);
        Assert.True(presentation.TrySelect(DaggerfallDeathPresentation.LoadGameAction, out DaggerfallDeathChoiceId selected));
        Assert.Equal(DaggerfallDeathChoiceId.LoadGame, selected);
        Assert.Equal(DaggerfallDeathChoiceId.LoadGame, presentation.View.Selected);
        Assert.False(presentation.TrySelect(DaggerfallDeathPresentation.QuitAction, out _));
        Assert.False(presentation.TrySelect("unknown", out _));
    }

    [Fact]
    public void Clear_removes_transient_death_effects_and_allows_the_next_session_to_enter()
    {
        DaggerfallDeathPresentation presentation = new(fadeSeconds: 0d);
        presentation.Enter();
        presentation.SetLoadAvailable(true);
        Assert.True(presentation.TrySelect(DaggerfallDeathPresentation.NewGameAction, out _));

        presentation.Clear();
        Assert.False(presentation.View.Active);
        Assert.Null(presentation.View.Selected);
        Assert.False(presentation.View.ControlsSuppressed);
        Assert.Equal(DaggerfallDeathCameraEffect.None, presentation.View.CameraEffect);
        Assert.True(presentation.Enter());
        Assert.Null(presentation.View.Selected);
    }

    [Fact]
    public void A_failed_load_can_reopen_the_death_choices()
    {
        DaggerfallDeathPresentation presentation = new(fadeSeconds: 0d);
        presentation.Enter();
        presentation.SetLoadAvailable(true);
        Assert.True(presentation.TrySelect(DaggerfallDeathPresentation.LoadGameAction, out _));

        presentation.ClearSelection();

        Assert.Null(presentation.View.Selected);
        Assert.True(presentation.View.Choices.All(choice => choice.Available));
        Assert.True(presentation.TrySelect(DaggerfallDeathPresentation.QuitAction, out _));
    }
}
