namespace WorldRpg.Kit.Controls;

/// <summary>
/// How a controller's sticks feel before the player changes them: how far one moves before it counts, as a share of its
/// reach, and how fast the looking one turns the view when it is pushed all the way.
/// </summary>
public sealed record ControllerInputTuning(float Deadzone, float LookYawRadiansPerSecond, float LookPitchRadiansPerSecond)
{
    public ControllerInputTuning Validate()
    {
        if (!float.IsFinite(Deadzone) || Deadzone is < 0f or >= 1f) throw new ArgumentOutOfRangeException(nameof(Deadzone));
        if (!float.IsFinite(LookYawRadiansPerSecond) || LookYawRadiansPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(LookYawRadiansPerSecond));
        if (!float.IsFinite(LookPitchRadiansPerSecond) || LookPitchRadiansPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(LookPitchRadiansPerSecond));
        return this;
    }
}
