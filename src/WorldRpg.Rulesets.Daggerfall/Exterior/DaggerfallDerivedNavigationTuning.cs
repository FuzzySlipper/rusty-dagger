using System.Text.Json;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// A grid the Engine derives from live collision about the player: the wild grid's (<see cref="DaggerfallWildNavigation"/>, the
/// <c>wildNavigation</c> tuning section) and the indoor grid's (<c>DaggerfallIndoorNavigation</c>, <c>indoorNavigation</c>).
/// </summary>
/// <param name="Radius">How far about the player the grid reaches, in metres, east and west and north and south.</param>
/// <param name="CellSize">Each cell's width, in metres.</param>
/// <param name="MoveDistance">How far the player goes from the box's middle, in metres, before the grid is derived about it again.</param>
/// <param name="RefreshSeconds">How long, in seconds, before the grid is derived again where the player stands, if collision has changed since (the ground streams in).</param>
/// <param name="VerticalReach">The box's height band, in metres: a reach below the player's band, the band, and a reach above it.</param>
internal sealed record DaggerfallDerivedNavigationTuning(float Radius, float CellSize, float MoveDistance, double RefreshSeconds, float VerticalReach)
{
    /// <summary>The most columns one derivation may cover.</summary>
    private const uint MostCells = 65_536;

    internal static DaggerfallDerivedNavigationTuning Default { get; } = new(96F, 1F, 32F, 10d, 32F);

    /// <summary>The columns a box of this radius and cell holds.</summary>
    internal uint Cells => (uint)Math.Pow(Math.Ceiling(2 * Radius / CellSize) + 1, 2);

    internal DaggerfallDerivedNavigationTuning Validate()
    {
        float[] positive = [Radius, CellSize, MoveDistance, VerticalReach];
        if (positive.Any(value => !float.IsFinite(value) || value <= 0) || !double.IsFinite(RefreshSeconds) || RefreshSeconds <= 0)
            throw new ArgumentException("A derived grid's radius, cell, move distance, refresh and vertical reach are above 0.");
        if (MoveDistance >= Radius) throw new ArgumentException("A derived grid is derived again before the player walks off it: its move distance is under its radius.");
        if (Cells > MostCells) throw new ArgumentException($"A derived grid covers at most {MostCells} cells; its radius and cell give {Cells}.");
        return this;
    }

    internal static DaggerfallDerivedNavigationTuning Read(JsonElement e) => new DaggerfallDerivedNavigationTuning(
        e.GetProperty("radius").GetSingle(), e.GetProperty("cellSize").GetSingle(), e.GetProperty("moveDistance").GetSingle(),
        e.GetProperty("refreshSeconds").GetDouble(), e.GetProperty("verticalReach").GetSingle()).Validate();
}
