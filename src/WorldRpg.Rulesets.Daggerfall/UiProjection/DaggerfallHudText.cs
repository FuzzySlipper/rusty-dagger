using System.Globalization;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>What the player holds: a drawn weapon (or bare hands) or a sheathed one.</summary>
internal sealed record DaggerfallWeaponView(bool Drawn, string Name);

/// <summary>
/// One command of the radial: what it is (<paramref name="Id"/>), its words, whether it can be used now and, when it cannot,
/// why.
/// </summary>
internal sealed record DaggerfallRadialCommand(string Id, string Label, bool Available, string? Reason = null);

/// <summary>
/// What use would do to the target the player aims at, standing or crouched, and what more there is to say of it
/// (a lock's difficulty, a shop's hours).
/// </summary>
internal sealed record DaggerfallInteractionPromptView(string Action, string Target, string? Detail = null);

/// <summary>
/// The words the HUD shows: interaction verbs, the weapon state, detector kinds and
/// distances. The DOM draws them and decides none of them.
/// </summary>
internal static class DaggerfallHudText
{
    /// <summary>The game's name as the title screen sets it.</summary>
    internal const string GameName = "Daggerfall";

    /// <summary>The menu panels the radial opens, in its ring order after the weapon, by the menu action that opens each.</summary>
    internal static readonly IReadOnlyList<(string Id, string Label)> RadialPanels =
        [("spells", "Spells"), (DaggerfallPanel.Inventory, "Inventory"), ("character", "Character"), ("journal", "Journal"),
         ("map", "Map"), ("transport", "Travel"), ("rest", "Rest"), ("menu", "Game menu")];

    /// <summary>The prompt's name for a target that carries no label of its own.</summary>
    internal static string TargetName(DaggerfallActivationTargetKind kind) => kind switch
    {
        DaggerfallActivationTargetKind.Door => "the door",
        DaggerfallActivationTargetKind.Portal => "the exit",
        DaggerfallActivationTargetKind.Container => "the container",
        DaggerfallActivationTargetKind.Corpse => "the body",
        DaggerfallActivationTargetKind.Item => "the item",
        DaggerfallActivationTargetKind.NoticeBoard => "the notice board",
        _ => "them",
    };

    /// <summary>The weapon state line: what is drawn, or that it is sheathed.</summary>
    internal static string WeaponState(DaggerfallWeaponView weapon) => weapon.Drawn ? "Drawn" : "Sheathed";

    /// <summary>The detector kind as the HUD names it.</summary>
    internal static string DetectorLabel(string kind) => kind switch
    {
        "magic" => "Detect magic",
        "enemy" => "Detect enemy",
        "treasure" => "Detect treasure",
        _ => "Detect",
    };

    /// <summary>A distance in whole metres.</summary>
    internal static string Distance(double metres) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, Math.Round(metres)):0} m");
}
