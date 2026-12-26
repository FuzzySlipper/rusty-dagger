using WorldRpg.Kit.Controls;

namespace WorldRpg.Kit.Actors;

/// <summary>What an actor moves through on a step, as its ruleset says.</summary>
public enum ActorNavigationMode
{
    Ground,
    Swimming,
    Flying,
    WaterWalking,
}

/// <summary>Where an actor goes on one step, and how far it may get and search for it.</summary>
public readonly record struct ActorNavigationRequest(
    WorldPoint Target,
    float MaximumStepUnits,
    uint MaximumVisited,
    ActorNavigationMode Mode = ActorNavigationMode.Ground,
    float StepSeconds = 1f / 60f)
{
    /// <summary>
    /// Whether it goes to someone, who may stand where nobody can walk: it then makes for the nearest ground beside them. To a
    /// spot like that there is no way.
    /// </summary>
    public bool ToSomeone { get; init; }

    public ActorNavigationRequest Validate()
    {
        Target.Validate();
        if (!float.IsFinite(MaximumStepUnits) || MaximumStepUnits <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(MaximumStepUnits));
        }

        if (MaximumVisited == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaximumVisited));
        }

        if (!Enum.IsDefined(Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(Mode));
        }

        if (!float.IsFinite(StepSeconds) || StepSeconds is < .001f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(StepSeconds));
        }

        return this;
    }
}
