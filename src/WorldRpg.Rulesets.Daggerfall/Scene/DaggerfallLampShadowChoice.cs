namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>Which lamps may cast a shadow: none, the big lamps, the main lamps or every lamp.</summary>
internal enum DaggerfallLampShadowLamps { Off, Big, Main, All }

/// <summary>The side of the sectors in which lamps ask for a shadow, against the tuned side; with none, every lamp of the site may ask.</summary>
internal enum DaggerfallLampShadowSectors { None, Half, Standard, Double, Quadruple }

/// <summary>
/// The player's lamp shadow preference, a video option: which lamps may cast, the sectors near the player in which they
/// ask, and whether lamps outdoors cast too. The tuning holds what each choice means (the reaches and the side).
/// </summary>
internal readonly record struct DaggerfallLampShadowChoice(DaggerfallLampShadowLamps Lamps, DaggerfallLampShadowSectors Sectors, bool Outdoors)
{
    /// <summary>The main lamps, in half-block sectors, indoors: what Patch chose to start from (#10867).</summary>
    internal static DaggerfallLampShadowChoice Default { get; } = new(DaggerfallLampShadowLamps.Main, DaggerfallLampShadowSectors.Standard, false);

    /// <summary>The sectors' side as a share of the tuned side; 0 for none.</summary>
    internal float SectorShare => Sectors switch
    {
        DaggerfallLampShadowSectors.None => 0f,
        DaggerfallLampShadowSectors.Half => .5f,
        DaggerfallLampShadowSectors.Double => 2f,
        DaggerfallLampShadowSectors.Quadruple => 4f,
        _ => 1f,
    };
}
