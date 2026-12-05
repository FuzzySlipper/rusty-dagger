using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>The small DOM projection for contextual activation: the last use's outcome and the conversation's page.</summary>
internal sealed record DaggerfallActivationView(string Message, bool Applied, DaggerfallDialogueView? Dialogue = null);

/// <summary>
/// Ruleset-owned activation projection state. The HUD adapter supplies the callback when it publishes
/// its normal snapshot; no browser-side state or secondary input path is introduced here.
/// </summary>
internal sealed class DaggerfallActivationPresentation
{
    private DaggerfallActivationView _view = new("", false);
    internal DaggerfallActivationView View => _view;

    internal void Report(DaggerfallActivationOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        _view = _view with { Message = outcome.Message, Applied = outcome.Applied };
    }

    internal void SetDialogue(DaggerfallDialogueView? dialogue) => _view = _view with { Dialogue = dialogue };

    internal void Publish(Action<DaggerfallActivationView> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        publish(_view);
    }
}
