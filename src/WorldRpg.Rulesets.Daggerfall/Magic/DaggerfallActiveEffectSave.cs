using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Stable current-state data for one Daggerfall active effect on Rusty Worlds' <c>Bodies</c> clock;
/// compiled policy rebuilds its live behavior and reversible contributions on restore.
/// </summary>
internal sealed record DaggerfallActiveEffectSave(
    [property: JsonRequired] string Instance,
    [property: JsonRequired] string EffectKey,
    [property: JsonRequired] string Source,
    long? CasterId,
    [property: JsonRequired] long TargetId,
    [property: JsonRequired] string Settings,
    string? Element,
    ulong? ItemId,
    [property: JsonRequired] ushort Stacks,
    [property: JsonRequired] JsonElement State,
    [property: JsonRequired] long EffectNumber,
    [property: JsonRequired] double Strength,
    [property: JsonRequired] double FirstStrength,
    [property: JsonRequired] double Begins,
    double? Lasts,
    [property: JsonRequired] long Times,
    [property: JsonRequired] bool Begun)
{
    public string? BundleId { get; init; }
    public string? BundleName { get; init; }
    public DaggerfallEffectBundleKind BundleKind { get; init; }
    public long BundleSequence { get; init; }
    public double Taken { get; init; }
    public double? WaitsSince { get; init; }
    public string? SameOverride { get; init; }
    public bool SuppressPeriodic { get; init; }

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Instance);
        ArgumentException.ThrowIfNullOrWhiteSpace(EffectKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(Settings);
        if (BundleSequence < 0) throw new ArgumentOutOfRangeException(nameof(BundleSequence));
        if (!Enum.IsDefined(BundleKind)) throw new ArgumentException("Saved effect bundle kind is not recognized.");
        if (TargetId <= 0 || CasterId is <= 0 || ItemId == 0 || Stacks == 0)
            throw new ArgumentOutOfRangeException(nameof(TargetId), "Saved effect identities and stacks must be positive.");
        if (State.ValueKind == JsonValueKind.Undefined)
            throw new ArgumentException("Saved effect state must be explicit.", nameof(State));
        if (EffectNumber < 0) throw new ArgumentOutOfRangeException(nameof(EffectNumber));
        if (!double.IsFinite(Strength) || Strength <= 0d) throw new ArgumentOutOfRangeException(nameof(Strength));
        if (!double.IsFinite(FirstStrength) || FirstStrength <= 0d) throw new ArgumentOutOfRangeException(nameof(FirstStrength));
        if (!double.IsFinite(Begins) || Begins < 0d) throw new ArgumentOutOfRangeException(nameof(Begins));
        if (Lasts is double lasts && (!double.IsFinite(lasts) || lasts <= 0d)) throw new ArgumentOutOfRangeException(nameof(Lasts));
        if (Times < 0) throw new ArgumentOutOfRangeException(nameof(Times));
        if (!double.IsFinite(Taken) || Taken < 0d) throw new ArgumentOutOfRangeException(nameof(Taken));
        if (WaitsSince is double waits && (!double.IsFinite(waits) || waits < 0d)) throw new ArgumentOutOfRangeException(nameof(WaitsSince));
    }
}
