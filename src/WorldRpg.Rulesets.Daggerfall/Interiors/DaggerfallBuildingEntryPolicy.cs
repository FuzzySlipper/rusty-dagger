using RustyWorlds.Days;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.World;

/// <summary>
/// The facts one exterior building door is judged by: the placed building's source type, faction and
/// quality, the current hour and holiday, and the player's standing with the building.
/// </summary>
internal sealed record DaggerfallBuildingEntryFacts(
    int BuildingType,
    int FactionId,
    int Quality,
    int Hour,
    int HolidayId,
    bool OwnedByPlayer = false,
    bool ActiveQuestBuilding = false,
    bool GuildHallAccessAnytime = false,
    bool GuildMember = false,
    bool OwnsShip = false,
    string? ClosedOverrideNotice = null);

/// <summary>Why a closed public building is closed, for the Information-mode notice.</summary>
internal readonly record struct DaggerfallBuildingClosedNotice(bool GuildHall, int OpensAtHour, int ClosesAtHour);

/// <summary>
/// Whether a building's entrance admits the player now, the lock strength a locked entrance offers to
/// lockpicking, bashing and Open, and the closed notice the use prompt shows for it.
/// </summary>
internal readonly record struct DaggerfallBuildingEntry(bool Unlocked, int LockValue, DaggerfallBuildingClosedNotice? Closed);

/// <summary>
/// Daggerfall's building-entry rule backed by Rusty Worlds <see cref="OpeningHours"/> and
/// <see cref="DayOverride"/> / <see cref="DayOverrides"/> for Tamriel holidays (DEC-14).
/// A building's entrance is locked or open by building type, hour, and active holiday overrides,
/// and a locked one resists at the building's quality over two.
/// </summary>
internal static class DaggerfallBuildingEntryPolicy
{
    internal const int HouseForSale = 1;
    internal const int GuildHall = 11;
    internal const int Temple = 14;
    internal const int Tavern = 15;
    internal const int Palace = 16;
    internal const int House1 = 17;
    internal const int House2 = 18;
    internal const int House4 = 20;
    internal const int Ship = 24;
    /// <summary>The calendar's holiday identity for Sun's Rest, when every shop is closed.</summary>
    internal const int SunsRestHoliday = 31;

    // Canonical public opening hours by source building type (25 in source means always open; 0..0 is always closed).
    private static readonly int[] OpenHours = [7, 8, 9, 8, 0, 9, 10, 10, 9, 6, 9, 11, 9, 9, 0, 0, 10, 0, 6, 6, 6, 6, 6, 6, 0];
    private static readonly int[] CloseHours = [22, 16, 19, 15, 25, 21, 19, 20, 18, 23, 23, 23, 20, 20, 25, 25, 16, 0, 18, 18, 18, 18, 18, 18, 25];

    private static readonly OpeningHours[] ScheduleTable = BuildScheduleTable();
    private static readonly DayOverrides EmptyOverrides = new();
    private static readonly DayOverrides SunsRestOverrides = new(new DayOverride(
        "suns-rest",
        hoursFor: (buildingKey, _, _) =>
            int.TryParse(buildingKey, out int bt) && DaggerfallNpcServiceFacts.IsShop(bt)
                ? new HoursOverride(OpeningHours.Closed(), "Closed for Sun's Rest.")
                : null));

    /// <summary>Rusty Worlds <see cref="OpeningHours"/> for <paramref name="buildingType"/>.</summary>
    internal static OpeningHours OpeningHoursFor(int buildingType) =>
        buildingType >= 0 && buildingType < ScheduleTable.Length
            ? ScheduleTable[buildingType]
            : OpeningHours.Closed();

    /// <summary>Rusty Worlds <see cref="DayOverrides"/> active on Tamriel holiday <paramref name="holidayId"/>.</summary>
    internal static DayOverrides HolidayOverrides(int holidayId) =>
        holidayId == SunsRestHoliday ? SunsRestOverrides : EmptyOverrides;

    /// <summary>Whether <paramref name="buildingType"/> is publicly open at <paramref name="hour"/> under Worlds' <see cref="OpeningHours"/>.</summary>
    internal static bool IsOpenHour(int buildingType, int hour) =>
        buildingType >= 0 && buildingType < ScheduleTable.Length
        && ScheduleTable[buildingType].IsOpen(hour);

    /// <summary>Whether <paramref name="buildingType"/> is publicly open at <paramref name="hour"/> on <paramref name="holidayId"/>.</summary>
    internal static bool IsOpenAt(int buildingType, double hour, int holidayId)
    {
        if (buildingType < 0 || buildingType >= ScheduleTable.Length) return false;
        OpeningHours effective = HolidayOverrides(holidayId).ResolveHours(
            buildingType.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ScheduleTable[buildingType],
            hour,
            out _);
        return effective.IsOpen(hour);
    }

    /// <summary>Reads the public opening and closing hours for a building type from the single authoritative table.</summary>
    internal static bool TryGetOpeningHours(int buildingType, out int openHour, out int closeHour)
    {
        if (buildingType >= 0 && buildingType < OpenHours.Length)
        {
            openHour = OpenHours[buildingType];
            closeHour = CloseHours[buildingType];
            return true;
        }
        openHour = 0;
        closeHour = 0;
        return false;
    }

    /// <summary>The donor's residences (<c>RMBLayout.IsResidence</c>), named only "Residence".</summary>
    internal static bool IsResidence(int buildingType) => buildingType is >= House1 and <= House4;

    /// <summary>
    /// The donor's quality-over-two building lock strength. Locked admission is separate, so quality one is locked at strength zero.
    /// </summary>
    internal static int LockValue(int quality) => Math.Max(0, quality) / 2;

    internal static DaggerfallBuildingEntry Evaluate(DaggerfallBuildingEntryFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Hour is < 0 or > 23) throw new ArgumentOutOfRangeException(nameof(facts), "An entry hour must be a calendar hour.");
        bool unlocked = IsUnlocked(facts);
        int type = facts.BuildingType;
        // ActivateBuilding shows the hours only for a closed store or guild hall below Temple, never a house for sale.
        DaggerfallBuildingClosedNotice? closed = !unlocked && type is >= 0 and < Temple && type != HouseForSale
            ? new(type == GuildHall, OpenHours[type], CloseHours[type])
            : null;
        return new(unlocked, unlocked ? 0 : LockValue(facts.Quality), closed);
    }

    private static bool IsUnlocked(DaggerfallBuildingEntryFacts facts)
    {
        int type = facts.BuildingType;
        // A player-owned house is always open, as is a residence an active quest has placed something in.
        if (facts.OwnedByPlayer) return true;
        if (facts.ActiveQuestBuilding && type is >= House1 and <= 22) return true;
        // Temporary shop/tavern bereavement or vacancy closure holds the exterior door shut regardless of hours.
        if (!string.IsNullOrWhiteSpace(facts.ClosedOverrideNotice)) return false;
        if (type == GuildHall) return facts.GuildHallAccessAnytime || IsOpenAt(type, facts.Hour, facts.HolidayId);
        // A Thieves Guild or Dark Brotherhood house admits only that guild's members.
        if (type == House2 && facts.FactionId != 0) return facts.GuildMember;
        if (type is >= House1 and <= House4) return IsOpenAt(type, facts.Hour, facts.HolidayId);
        if (DaggerfallNpcServiceFacts.IsShop(type)) return IsOpenAt(type, facts.Hour, facts.HolidayId);
        if (type is >= 0 and <= Palace) return IsOpenAt(type, facts.Hour, facts.HolidayId);
        return type == Ship && facts.OwnsShip;
    }

    private static OpeningHours[] BuildScheduleTable()
    {
        OpeningHours[] table = new OpeningHours[OpenHours.Length];
        for (int i = 0; i < OpenHours.Length; i++)
        {
            int open = OpenHours[i], close = CloseHours[i];
            table[i] = close >= 24 ? OpeningHours.AlwaysOpen()
                : open == close ? OpeningHours.Closed()
                : new OpeningHours(open, close);
        }
        return table;
    }
}
