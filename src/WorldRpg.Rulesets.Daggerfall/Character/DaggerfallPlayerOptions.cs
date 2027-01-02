using Rusty.Engine;
using Rusty.Engine.Options;
using WorldRpg.Rulesets.Daggerfall.Presentation;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Dagger's own options, beside the Engine's in the options menu. The Engine keeps what the player chose for the install.
/// The values here are as of the last <see cref="Read"/>, which the session makes once in each update.
/// </summary>
internal sealed class DaggerfallPlayerOptions : IDisposable
{
    private const string Video = "video", Shadows = "Lamp shadows", World = "World", Buildings = "Buildings", Interiors = "Interiors";

    internal static readonly ToggleOption ActionDrivenTimeOption = new("actionDrivenTime", "Action-driven time", start: false)
    {
        Description = "Time stands still while you are idle or looking around. Moving and acting let it run; swings and jumps finish before it stops.",
    };
    internal static readonly ToggleOption AutosaveOption = new("autosave", "Autosave", start: true)
    {
        Description = "The game saves itself while you play, before a rest or a journey, after one, at a dungeon's door and when you quit. The last three are kept beside your own saves.",
    };
    internal static readonly ToggleOption ModestyOption = new("modesty", "Modesty", start: false)
    {
        Description = "Covers the bare skin of revealing figures with plain skin.",
    };
    internal static readonly ChoiceOption<DaggerfallLampShadowLamps> LampShadowsOption = new("lampShadows", "Lamp shadows",
        DaggerfallLampShadowChoice.Default.Lamps,
        (DaggerfallLampShadowLamps.Off, "Off"), (DaggerfallLampShadowLamps.Big, "Big lamps"),
        (DaggerfallLampShadowLamps.Main, "Main lamps"), (DaggerfallLampShadowLamps.All, "All lamps"))
    {
        Tab = Video, Group = Shadows,
        Description = "Which lamps near you cast shadows, by how far they light: only the farthest-reaching, every lamp that lights a room, or every lamp, candles too. The shadow budget keeps the nearest.",
    };
    internal static readonly ChoiceOption<DaggerfallLampShadowSectors> ShadowSectorsOption = new("shadowSectors", "Shadow sectors",
        DaggerfallLampShadowChoice.Default.Sectors,
        (DaggerfallLampShadowSectors.None, "None"), (DaggerfallLampShadowSectors.Half, "0.5× standard"),
        (DaggerfallLampShadowSectors.Standard, "Standard"), (DaggerfallLampShadowSectors.Double, "2× standard"),
        (DaggerfallLampShadowSectors.Quadruple, "4× standard"))
    {
        Tab = Video, Group = Shadows,
        Description = "Lamps cast only in your part of a place and the parts around it. Larger parts let more far lamps cast; None lets every lamp of the place.",
    };
    internal static readonly ToggleOption OutdoorLampShadowsOption = new("outdoorLampShadows", "Outdoor lamp shadows", DaggerfallLampShadowChoice.Default.Outdoors)
    {
        Tab = Video, Group = Shadows,
        Description = "Street lamps and lamps outdoors cast shadows too, near you, beside the sun's.",
    };
    internal static readonly ToggleOption InteriorExtrudeOption = new("interiorExtrude", "Interior outward relief", start: true)
    {
        Tab = Video, Group = Interiors,
        Description = "Carved stonework, bricks and reliefs stand out from interior and dungeon walls.",
    };
    internal static readonly RangeOption InteriorExtrudeDepthOption = Share("interiorExtrudeDepth", "Outward relief depth", 20, 200, 10,
        DaggerfallInteriorExtrudeTuning.Default.DepthScale, Interiors, "How far interior stonework and carvings stand out from walls.");
    internal static readonly RangeOption InteriorExtrudeCutoffOption = Share("interiorExtrudeCutoff", "Outward relief cutoff", 10, 70, 5,
        DaggerfallInteriorExtrudeTuning.Default.Cutoff, Interiors, "How much of each wall rises outward rather than staying recessed.");
    internal static readonly RangeOption InteriorExtrudeDistanceOption = Share("interiorExtrudeDistance", "Outward relief distance", 50, 300, 25,
        DaggerfallInteriorExtrudeTuning.Default.DistanceScale, Interiors, "How far from you outward interior relief reaches before it fades back to the wall.");

    // Ground cover grows, and building relief draws, only from a refreshed art set, so they are offered only with one.
    internal static readonly ToggleOption GroundCoverGrowsOption = new("groundCoverGrows", "Ground cover", start: true)
    {
        Tab = Video, Group = World,
        Description = "Grass, tufts and relief that lift the ground near you.",
    };
    internal static readonly RangeOption GroundCoverOption = Share("groundCover", "Ground cover distance", 50, 200, 10, 1, World,
        "How far ground cover reaches, against its usual distance. Farther costs more to draw.");
    internal static readonly ToggleOption ExteriorExtrudeOption = new("exteriorExtrude", "Building outward relief", start: true)
    {
        Tab = Video, Group = Buildings,
        Description = "Stonework, timber, reliefs and trim stand out from building walls.",
    };
    internal static readonly RangeOption SurfaceReliefOption = Share("surfaceRelief", "Surface relief", 0, 200, 10, .6f, Buildings,
        "How deep walls, doors and roofs look up close. 0% draws them flat.");
    internal static readonly RangeOption ReliefDistanceOption = Share("reliefDistance", "Relief distance", 50, 2000, 25, 1, Buildings,
        "How far from you walls, doors and roofs keep their relief before it fades flat, against its usual distance. Farther costs more to draw.");

    internal static readonly ToggleOption SeaWavesOption = new("seaWaves", "Waves on the sea", start: true)
    {
        Tab = Video, Group = World,
        Description = "The sea moves with wind and swell and breaks on the shore. Without waves it lies still and costs less.",
    };

    private static readonly PlayerOption[] Always =
    [
        ActionDrivenTimeOption, AutosaveOption, ModestyOption, LampShadowsOption, ShadowSectorsOption, OutdoorLampShadowsOption,
        InteriorExtrudeOption, InteriorExtrudeDepthOption, InteriorExtrudeCutoffOption, InteriorExtrudeDistanceOption,
        SeaWavesOption,
    ];
    private static readonly PlayerOption[] WithRefreshedArt =
        [GroundCoverGrowsOption, GroundCoverOption, ExteriorExtrudeOption, SurfaceReliefOption, ReliefDistanceOption];

    private readonly PlayerOptions _options;
    private readonly bool _refreshedArt;
    private ulong? _revision;

    internal DaggerfallPlayerOptions(IEngineContext engine, bool refreshedArt)
    {
        _refreshedArt = refreshedArt;
        _options = new PlayerOptions(engine, refreshedArt ? [.. Always, .. WithRefreshedArt] : Always);
        // Every bus is on the Sound tab from the first start, before anything has played on it.
        foreach (PlayerOptionPart part in (PlayerOptionPart[])[PlayerOptionPart.Music, PlayerOptionPart.Ambience, PlayerOptionPart.Effects,
            PlayerOptionPart.InterfaceSounds, PlayerOptionPart.InterfaceSize]) _options.Use(part);
        Read();
    }

    /// <summary>Whether idle gameplay holds Engine time until the player moves or acts.</summary>
    internal bool ActionDrivenTime { get; private set; }

    /// <summary>Whether the game saves itself, on quitting too.</summary>
    internal bool Autosave { get; private set; } = true;

    /// <summary>Whether revealing figures are drawn covered.</summary>
    internal bool Modesty { get; private set; }

    /// <summary>Which lamps cast shadows near the player, in what sectors, and whether outdoors too.</summary>
    internal DaggerfallLampShadowChoice LampShadows { get; private set; }

    /// <summary>Whether refreshed ground cover grows near the player, and how far, as a share of its tuned reach.</summary>
    internal (bool Grows, float Distance) GroundCover { get; private set; } = (true, 1);

    /// <summary>Whether exterior building walls, doors and roofs project outward silhouette relief.</summary>
    internal bool ExteriorExtrude { get; private set; } = true;

    /// <summary>How deep buildings' relief draws near the player, and how far it reaches, as shares of the authored depth and the tuned fade.</summary>
    internal (float Strength, float Distance) SurfaceRelief { get; private set; } = (.6f, 1);

    /// <summary>Whether interior and dungeon walls project outward silhouette relief, and how.</summary>
    internal bool InteriorExtrude { get; private set; }
    internal DaggerfallInteriorExtrudeTuning InteriorExtrudeTuning { get; private set; }

    /// <summary>Whether the Engine's ocean waves are drawn on the sea (#12716).</summary>
    internal bool SeaWaves { get; private set; } = true;

    /// <summary>Takes in what the player has chosen since the last read.</summary>
    /// <returns>Whether anything has changed.</returns>
    internal bool Read()
    {
        ulong revision = _options.Revision;
        if (revision == _revision) return false;
        _revision = revision;
        ActionDrivenTime = _options.Get(ActionDrivenTimeOption);
        Autosave = _options.Get(AutosaveOption);
        Modesty = _options.Get(ModestyOption);
        LampShadows = new(_options.Get(LampShadowsOption), _options.Get(ShadowSectorsOption), _options.Get(OutdoorLampShadowsOption));
        InteriorExtrude = _options.Get(InteriorExtrudeOption);
        InteriorExtrudeTuning = new(Share(InteriorExtrudeDepthOption), Share(InteriorExtrudeCutoffOption), Share(InteriorExtrudeDistanceOption));
        SeaWaves = _options.Get(SeaWavesOption);
        if (!_refreshedArt) return true;
        GroundCover = (_options.Get(GroundCoverGrowsOption), Share(GroundCoverOption));
        ExteriorExtrude = _options.Get(ExteriorExtrudeOption);
        SurfaceRelief = (Share(SurfaceReliefOption), Share(ReliefDistanceOption));
        return true;
    }

    /// <summary>Takes these options off the menu. What the player chose stays kept.</summary>
    public void Dispose() => _options.Dispose();

    private float Share(RangeOption option) => _options.Get(option) / 100f;

    private static RangeOption Share(string name, string label, float minimum, float maximum, float step, float start, string group, string description) =>
        new(name, label, minimum, maximum, step, MathF.Round(start * 100f)) { Unit = "%", Tab = Video, Group = group, Description = description };
}
