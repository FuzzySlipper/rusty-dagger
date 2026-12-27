using System.Text.Json;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.Modules.Combat;

/// <summary>How much an attack moves the body behind it, against a long blade's 1, and how many admitted steps its landing catches world time.</summary>
internal readonly record struct DaggerfallStrikeWeight(double Heft, int HitStopSteps);

/// <summary>How the player's blows, and those they take, move the view and the held weapon. Nothing here changes what a blow does.</summary>
/// <param name="Weights">Each weapon skill's weight, and the kick's, the shot's and the cast's by attack.</param>
/// <param name="HitStopRate">The rate world time runs at through a hit-stop.</param>
/// <param name="PowerHitStopSteps">How many steps a power attack adds to its weapon's hit-stop.</param>
/// <param name="PowerScale">What a power attack's motion is scaled by.</param>
/// <param name="Swing">How far the view goes with a cut straight across (yaw, roll) and straight up (pitch).</param>
/// <param name="WindupShare">The share of that it leans the other way as the attack winds up.</param>
/// <param name="HoldShare">The share of the recovery the finish is held for.</param>
/// <param name="ThrustDegrees">A path shorter than this is a thrust, which has no side to lean to.</param>
/// <param name="SwingSettleRate">How fast a swing that was stopped or cut settles, per second.</param>
/// <param name="LandedCarry">The share of its swing a blow keeps through a target that barely gives.</param>
/// <param name="StaggerCarry">The share it keeps through a target it staggers.</param>
/// <param name="KnockdownCarry">The share it keeps through a target it knocks down.</param>
/// <param name="Landed">How far a landed blow jolts the view along its cut, short of the full swing a miss makes.</param>
/// <param name="Turned">How far a blow the target turned throws the view back, no further than the full swing.</param>
/// <param name="Taken">How far a blow the player takes knocks the view: back, and away from its side.</param>
/// <param name="TakenFullShare">The share of the player's health a blow must take to knock by all of it.</param>
/// <param name="TakenLeast">The share of it the slightest blow knocks by.</param>
/// <param name="GuardedScale">What is left of the least of it for a blow the guard stopped.</param>
/// <param name="KnockSettleRate">How fast a knock settles, per second.</param>
/// <param name="LandedArms">How far a landed blow holds the arms back, in metres.</param>
/// <param name="TurnedArms">How far a turned blow throws them back.</param>
/// <param name="TakenArms">How far a blow the player takes shoves them.</param>
/// <param name="GuardedArms">How far a blow caught on a raised guard drives them in.</param>
/// <param name="BrokenArms">How far a guard that breaks throws them down.</param>
internal sealed record DaggerfallStrikeFeelTuning(IReadOnlyDictionary<string, DaggerfallStrikeWeight> Weights,
    double HitStopRate, int PowerHitStopSteps, double PowerScale, ViewLean Swing, double WindupShare, double HoldShare, double ThrustDegrees, double SwingSettleRate,
    double LandedCarry, double StaggerCarry, double KnockdownCarry, ViewLean Landed, ViewLean Turned, ViewLean Taken, double TakenFullShare, double TakenLeast, double GuardedScale,
    double KnockSettleRate, double LandedArms, double TurnedArms, double TakenArms, double GuardedArms, double BrokenArms)
{
    internal static DaggerfallStrikeFeelTuning Default { get; } = new(
        new Dictionary<string, DaggerfallStrikeWeight>(StringComparer.Ordinal)
        {
            [DaggerfallSkills.ShortBlade] = new(.65d, 1),
            [DaggerfallSkills.LongBlade] = new(1d, 1),
            [DaggerfallSkills.Axe] = new(1.2d, 2),
            [DaggerfallSkills.BluntWeapon] = new(1.3d, 2),
            [DaggerfallSkills.HandToHand] = new(.6d, 1),
            [DaggerfallAttackIds.Kick] = new(1.2d, 2),
            [DaggerfallAttackIds.Shot] = new(.4d, 1),
            [DaggerfallAttackIds.Cast] = new(.5d, 1),
        },
        .25d, 1, 1.4d, new(1.2d, .8d, 2.2d), .4d, .2d, 30d, 9d, .25d, .5d, .8d, new(1.1d, .7d, 2d), new(1.2d, .8d, 2.1d), new(2.2d, 1.2d, 3d), .2d, .35d, .4d,
        11d, .015d, .06d, .03d, .06d, .14d);

    /// <summary>The weight behind an attack: its own where it has one, or the weapon's.</summary>
    internal DaggerfallStrikeWeight For(string attack, string skill)
    {
        if (!Weights.TryGetValue(attack, out DaggerfallStrikeWeight weight) && !Weights.TryGetValue(skill, out weight))
            throw new InvalidOperationException($"Strike feel tuning has no weight for '{attack}' with '{skill}'.");
        return attack == DaggerfallAttackIds.PowerOut ? new(weight.Heft * PowerScale, weight.HitStopSteps + PowerHitStopSteps) : weight;
    }

    internal static DaggerfallStrikeFeelTuning Read(JsonElement root)
    {
        Dictionary<string, DaggerfallStrikeWeight> weights = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in root.GetProperty("weights").EnumerateObject())
            weights.Add(entry.Name, new(Positive(entry.Value, "heft"), (int)Positive(entry.Value, "hitStopSteps")));
        return new(weights, Positive(root, "hitStopRate"), (int)Positive(root, "powerHitStopSteps"), Positive(root, "powerScale"),
            Lean(root, "swing"), Share(root, "windupShare"), Share(root, "holdShare"), Positive(root, "thrustDegrees"), Positive(root, "swingSettleRate"),
            Share(root, "landedCarry"), Share(root, "staggerCarry"), Share(root, "knockdownCarry"), Lean(root, "landed"), Lean(root, "turned"), Lean(root, "taken"),
            Share(root, "takenFullShare"), Share(root, "takenLeast"), Share(root, "guardedScale"), Positive(root, "knockSettleRate"),
            Positive(root, "landedArms"), Positive(root, "turnedArms"), Positive(root, "takenArms"), Positive(root, "guardedArms"), Positive(root, "brokenArms"));
    }

    private static ViewLean Lean(JsonElement parent, string name)
    {
        JsonElement lean = parent.GetProperty(name);
        return new(Positive(lean, "pitch"), Positive(lean, "yaw"), Positive(lean, "roll"));
    }

    private static double Share(JsonElement parent, string name) => Positive(parent, name) is <= 1d and var value
        ? value : throw new InvalidOperationException($"Strike feel tuning '{name}' is a share, at most 1.");

    private static double Positive(JsonElement parent, string name) => parent.GetProperty(name).GetDouble() is > 0d and var value && double.IsFinite(value)
        ? value : throw new InvalidOperationException($"Strike feel tuning '{name}' must be positive.");
}
