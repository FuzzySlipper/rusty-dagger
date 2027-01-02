using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallQuestLocationTransition(int? Current, int? Previous)
{
    internal void Validate()
    {
        foreach (int? kind in new[] { Current, Previous })
            if (kind is { } value && !Enum.IsDefined((DaggerfallSiteKind)value)) throw new ArgumentException("Quest exterior transition has an unknown location kind.");
    }
    internal DaggerfallQuestLocationTransition Observe(int? current) => current == Current ? this : new(current, Current);
}

internal sealed partial class DaggerfallQuestInstances
{
    private Func<DaggerfallQuestLocationRead>? _worldRead;
    internal void BindWorldRead(Func<DaggerfallQuestLocationRead> read) => _worldRead = read;
    private void InitializeWorldTriggers(DaggerfallQuestRuntimeInstance instance, DaggerfallWorldsQuestDocument doc)
    {
        int? currentKind = WorldRead().ExteriorLocation is { } site ? (int)site.Kind : null;
        foreach (WorldsQuestWaitSpec wait in doc.Waits)
        {
            int i = 0;
            foreach (WorldsQuestConditionSpec cond in wait.AllConditions())
            {
                if (cond.Kind is "pc-enters" or "pc-exits")
                    instance.SetReceipt(ReceiptKey(wait.Name, "cond", i), new(null, null) { Location = new(currentKind, null) });
                i++;
            }
        }
    }
    private DaggerfallQuestLocationRead WorldRead() => (_worldRead ?? throw new InvalidOperationException("Quest world reader has not been composed."))();
    private bool PlayerAt(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation)
    {
        var current = WorldRead();
        if (operation.Kind == DaggerfallQuestTaskOperationKind.PcAt) return IsAtPlace(instance, operation.Targets[0]);
        var place = WorldPlace(operation);
        return place.P1 switch
        {
            0 => current.Profile.ProfileKind == DaggerfallWorldProfileKind.Interior && current.Profile.InteriorBuilding is { } building
                && DaggerfallQuestPlaceAllocator.BuildingMatches(building.BuildingType, building.FactionId, place.P2, place.P3),
            1 => current.Profile.ProfileKind == DaggerfallWorldProfileKind.Dungeon && (place.P2 == -1 || current.DungeonType == place.P2),
            _ => throw new NotSupportedException($"PcAt any '{place.Name}' at line {operation.SourceLine} requires a building or dungeon table discriminator, observed p1={place.P1}."),
        };
    }
    private DaggerfallQuestPlace WorldPlace(DaggerfallQuestTaskOperation operation)
    {
        try { return _definitions.QuestSources.Tables.Places.Resolve(operation.Targets[0]); }
        catch (KeyNotFoundException) { throw new NotSupportedException($"Place type '{operation.Targets[0]}' is absent from the admitted quest table."); }
    }
    private bool WorldTransition(DaggerfallQuestTaskOperation operation, DaggerfallQuestReceiptHolder holder)
    {
        var place = WorldPlace(operation);
        if (place.P1 != 2) throw new NotSupportedException($"Quest exterior transition '{place.Name}' at line {operation.SourceLine} requires p1=2, observed {place.P1}.");
        int? kind = WorldRead().ExteriorLocation is { } location ? (int)location.Kind : null;
        var saved = holder.OperationState[0];
        var observed = saved.Location is { } previous ? previous.Observe(kind) : new DaggerfallQuestLocationTransition(kind, null);
        holder.OperationState[0] = saved with { Location = observed };
        int? target = operation.Kind == DaggerfallQuestTaskOperationKind.WhenPcEnters ? observed.Current : observed.Previous;
        return target is { } actual && (place.P2 == -1 || place.P2 == actual);
    }
}
