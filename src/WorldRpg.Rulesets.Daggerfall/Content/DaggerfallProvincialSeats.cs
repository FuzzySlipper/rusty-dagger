using System.Collections.ObjectModel;
using System.Text.Json;

namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>
/// A province's capital seat: the building in one of its towns where its noble house holds court (#11156). It is
/// content (<c>world/provincial-seats.json</c>), so finding a province's capital reads no location's detail.
/// <paramref name="Block"/> is the RMB block the building stands in, which appears once in the town.
/// </summary>
internal sealed record DaggerfallProvincialSeat(DaggerfallSiteRecord Site, string Block, int BuildingIndex);

internal static partial class DaggerfallBaseContent
{
    /// <summary>
    /// Reads the provinces' capital seats. Each names a town of its own region and a block that appears in that town
    /// once; the building is a location's detail, so <c>ProvincialSeatsTests</c> checks it, not the reader.
    /// </summary>
    private static IReadOnlyDictionary<int, DaggerfallProvincialSeat> ReadProvincialSeats(
        JsonElement root,
        DaggerfallLocationSet locations,
        DaggerfallContentDiagnostics diagnostics)
    {
        Dictionary<int, DaggerfallProvincialSeat> seats = [];
        if (!root.TryGetProperty("provincialSeats", out JsonElement section) || section.ValueKind == JsonValueKind.Null)
            return new ReadOnlyDictionary<int, DaggerfallProvincialSeat>(seats);
        JsonElement obj = Object(section, "provincialSeats", diagnostics);
        if (obj.ValueKind != JsonValueKind.Object)
            return new ReadOnlyDictionary<int, DaggerfallProvincialSeat>(seats);

        Dictionary<DaggerfallSiteId, DaggerfallSiteRecord> sites = locations.Records.ToDictionary(site => site.Id);
        foreach (JsonElement item in Array(obj, "seats", diagnostics))
        {
            JsonElement seat = Object(item, "provincialSeats.seat", diagnostics);
            if (seat.ValueKind != JsonValueKind.Object) continue;
            RejectDuplicateProperties(seat, "provincialSeats.seat", diagnostics);
            int region = Integer(seat, "region", diagnostics);
            DaggerfallSiteId id = new(region, Integer(seat, "location", diagnostics));
            string block = Text(seat, "block", diagnostics);
            int building = Integer(seat, "building", diagnostics);
            if (!sites.TryGetValue(id, out DaggerfallSiteRecord? site) || site.Exterior is null)
                diagnostics.Add($"Provincial seat of region {region} names location {id.Region}/{id.Index}, which is no published exterior.");
            else if (site.Exterior.Blocks.Count(placed => string.Equals(placed.SourceName, block, StringComparison.OrdinalIgnoreCase)) != 1)
                diagnostics.Add($"Provincial seat of region {region} names block '{block}', which location {id.Region}/{id.Index} does not have exactly once.");
            else if (building < 0)
                diagnostics.Add($"Provincial seat of region {region} names building {building}.");
            else if (!seats.TryAdd(region, new DaggerfallProvincialSeat(site, block, building)))
                diagnostics.Add($"Provincial seat of region {region} is declared more than once.");
        }
        return new ReadOnlyDictionary<int, DaggerfallProvincialSeat>(seats);
    }
}
