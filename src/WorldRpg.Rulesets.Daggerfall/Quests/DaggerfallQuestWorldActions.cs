using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallQuestWorldUpdate(string Kind, int? Region, int? Location, string? LocationName, string Variant)
{
    /// <summary>
    /// The location the update names in the catalog: by region and index, or by name in a region, which the donor logs
    /// and skips when it resolves to no location or to several (null). A location by index the catalog lacks is refused.
    /// </summary>
    internal DaggerfallSiteId? Site(IEnumerable<DaggerfallSiteRecord> records)
    {
        if (Kind == "locationnew")
        {
            DaggerfallSiteRecord[] named = [.. records.Where(value => value.Region == Region && value.Name == LocationName)];
            if (named.Length == 1) return named[0].Id;
            System.Diagnostics.Trace.TraceWarning($"WorldUpdate location '{LocationName}' in region {Region} resolves to {named.Length} admitted locations; no variant is set.");
            return null;
        }

        DaggerfallSiteId site = new(Region!.Value, Location!.Value);
        return records.Any(value => value.Id == site) ? site
            : throw new NotSupportedException($"WorldUpdate location '{site}' is absent from the canonical catalog.");
    }
}

internal sealed partial class DaggerfallQuestInstances : IDaggerfallQuestItemDrops
{
    /// <summary>Whether any of these quests states a world update anywhere, which only running it can tell is taken.</summary>
    internal bool StateWorldUpdates(IEnumerable<string> sourceFiles) => sourceFiles.Any(sourceFile =>
    {
        DaggerfallWorldsQuestDocument doc = Document(sourceFile);
        return doc.Waits.Any(w => w.Actions?.Any(a => a.Kind == "world-update") == true)
            || doc.Limits.Any(l => l.Actions?.Any(a => a.Kind == "world-update") == true);
    });

    private Func<DaggerfallQuestRuntimeInstance, DaggerfallQuestTaskOperation, bool>? _worldAction;
    internal void BindWorldActions(Func<DaggerfallQuestRuntimeInstance, DaggerfallQuestTaskOperation, bool> apply) => _worldAction = apply;
    private bool WorldAction(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation) =>
        (_worldAction ?? throw new InvalidOperationException("Quest world actions are not composed."))(instance, operation);

    private IEnumerable<(DaggerfallQuestRuntimeInstance Instance, string Key, DaggerfallQuestTaskOperation Operation)> DropWatchers(DaggerfallItemInstanceMetadata item)
    {
        if (item.QuestId is not { } quest || item.QuestItemSymbol is not { } symbol || !_instances.TryGetValue(quest, out var instance)
            || instance.Lifecycle != DaggerfallQuestLifecycle.Active) yield break;
        var wq = WorldsQuest(instance);
        if (wq is not { IsOpen: true }) yield break;
        DaggerfallWorldsQuestDocument doc = Document(instance.SourceFile);
        foreach (WorldsQuestWaitSpec wait in doc.Waits)
        {
            if (!wq.Waits.Contains(wait.Name)) continue;
            int index = 0;
            foreach (WorldsQuestConditionSpec cond in wait.AllConditions())
            {
                int currentIndex = index++;
                if (cond.Kind != "dropped-at") continue;
                DaggerfallQuestTaskOperation op = DaggerfallWorldsQuestOps.FromCondition(cond, currentIndex);
                if (op.Targets.Length >= 2 && op.Targets[0] == symbol)
                    yield return (instance, ReceiptKey(wait.Name, "cond", currentIndex), op);
            }
        }
    }
    /// <summary>The original's <c>AllowDrop</c>: a running drop-at-place wait for the item has the player at its place.</summary>
    public bool MayLeave(DaggerfallItemInstanceMetadata item) =>
        DropWatchers(item).Any(watch => IsAtPlace(watch.Instance, watch.Operation.Targets[1]));
    /// <summary>The original's <c>PlayerDropped</c>, set for the watchers whose place the player is at.</summary>
    public void Left(DaggerfallItemInstanceMetadata item)
    {
        bool any = false;
        foreach (var watch in DropWatchers(item))
            if (IsAtPlace(watch.Instance, watch.Operation.Targets[1]))
            {
                watch.Instance.SetReceipt(watch.Key, watch.Instance.GetReceipt(watch.Key) with { ItemDropped = true });
                any = true;
            }
        if (any) _pendingEvents.Add(DaggerfallWorldsQuestEvents.DroppedItem);
    }
    /// <summary>Picked up again before its wait read the drop: the drop no longer counts.</summary>
    public void Returned(DaggerfallItemInstanceMetadata item)
    {
        foreach (var watch in DropWatchers(item))
            watch.Instance.SetReceipt(watch.Key, watch.Instance.GetReceipt(watch.Key) with { ItemDropped = false });
    }
    private bool IsAtPlace(DaggerfallQuestRuntimeInstance instance, string symbol)
    {
        var binding = DaggerfallQuestPlacements.Destination(instance.Resources, symbol);
        var current = WorldRead();
        return binding.PlaceSelection?.Kind == DaggerfallWorldProfileKind.Exterior
            ? current.Profile.ProfileKind == DaggerfallWorldProfileKind.Exterior && current.ExteriorLocation?.Id == binding.Places[0].Require()
            : DaggerfallQuestPlacements.Matches(binding, current.Profile);
    }
}

/// <summary>
/// What a quest does to the world: a location's variant (a world update), revealing a place on the map with its note, and
/// sending the player to a quest place's spawn marker.
/// </summary>
/// <remarks>The admitted site catalog and the profile the player stands in change with the site, so they are read as they
/// are asked; moving the player and dropping the return destination are the site crossing's (Interiors), handed in.</remarks>
internal sealed class DaggerfallQuestWorldActions(DaggerfallSiteContext directory, DaggerfallDefinitions definitions, DaggerfallBookNotebook notebook,
    Func<DaggerfallSiteProfiles?> profiles, Func<DaggerfallSiteProfile> currentProfile,
    Func<DaggerfallWorldProfileKey, DaggerfallSiteAnchor, bool> relocatePlayer, Action clearReturnDestination)
{
    internal bool Apply(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        if (operation.Kind == DaggerfallQuestTaskOperationKind.WorldUpdate)
        {
            var update = operation.WorldUpdate!;
            var worldProfiles = profiles() ?? throw new NotSupportedException("WorldUpdate requires an admitted site catalog.");
            if (update.Site(directory.Records) is { } site) worldProfiles.SetLocationVariant(site, update.Variant);
            return true;
        }
        if (operation.Kind == DaggerfallQuestTaskOperationKind.RevealPlace)
        {
            var revealBinding = DaggerfallQuestPlacements.Destination(instance.Resources, operation.Targets[0]);
            var targetSite = revealBinding.Places.Single().Require();
            var location = directory.Records.SingleOrDefault(value => value.Id == targetSite)
                ?? throw new NotSupportedException($"Reveal location '{targetSite}' is absent from the canonical catalog.");
            string? note = operation.Step == 1 ? definitions.Text.RequireInternalEntry("readMap", 0).Replace("%map", location.Name, StringComparison.Ordinal) : null;
            directory.Discover(location.Id);
            if (note is not null) notebook.Add(note);
            return true;
        }
        var binding = DaggerfallQuestPlacements.Destination(instance.Resources, operation.Targets[0]);
        DaggerfallSiteId place = binding.Places[0].Require();
        DaggerfallWorldProfileKey? key = DaggerfallQuestPlacements.ProfileKey(binding);
        DaggerfallSiteProfile? destination = key is not { } id ? null
            : profiles() is { } admitted ? (admitted.TryGet(id, out DaggerfallSiteProfile resolved) ? resolved : null)
            : currentProfile().ProfileKey == id ? currentProfile() : null;
        if (destination is null || !DaggerfallQuestPlacements.Matches(binding, destination))
            throw new NotSupportedException($"Quest teleport Place '{operation.Targets[0]}' has no admitted world profile.");
        var markers = DaggerfallQuestPlacements.SourceOrder(destination, directory.Require(place), DaggerfallSiteMarkerKind.QuestSpawn);
        if (markers.Length == 0) throw new NotSupportedException($"Quest teleport Place '{operation.Targets[0]}' has no admitted spawn marker.");
        int index = operation.MarkerIndex is { } requested && requested < markers.Length ? requested : 0;
        var marker = markers[index];
        if (!relocatePlayer(destination.ProfileKey, new("quest-teleport", marker.Position, 0, 0))) return false;
        clearReturnDestination();
        return true;
    }
}
