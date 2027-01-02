using System.Globalization;
using System.Text.Json.Serialization;
using Rusty.Engine;
using RustyWorlds.Questing;
using WorldRpg.Kit;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.Travel;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>The durable lifecycle of one instantiated quest source.</summary>
internal enum DaggerfallQuestLifecycle { Active, Completed, Failed, Ended, Tombstoned }
/// <summary>The stable product identity carried by a declared quest resource.</summary>
internal enum DaggerfallQuestResourceBindingKind { Actor, Item, Place, Pending }

/// <summary>A typed binding for one resource, without Engine handles.</summary>
internal sealed record DaggerfallQuestStackBinding(DaggerfallItemOwnerSave Owner, string StackId)
{
    internal void Validate(string owner)
    {
        ArgumentNullException.ThrowIfNull(Owner);
        _ = new DaggerfallItemOwner(Owner.Scope, Owner.Id).Validate();
        ArgumentException.ThrowIfNullOrWhiteSpace(StackId);
    }
}

internal sealed record DaggerfallQuestResourceBinding(DaggerfallQuestResourceBindingKind Kind, long[] ActorIds, ulong[] UniqueItemIds,
    DaggerfallQuestStackBinding[] Stacks, DaggerfallSiteIdSave[] Places)
{
    public DaggerfallQuestBuildingClaim? Building { get; init; }
    public DaggerfallQuestPlaceSelection? PlaceSelection { get; init; }
    internal static DaggerfallQuestResourceBinding Pending() => new(DaggerfallQuestResourceBindingKind.Pending, [], [], [], []);
    internal static DaggerfallQuestResourceBinding Actors(params long[] actorIds) => new(DaggerfallQuestResourceBindingKind.Actor, actorIds, [], [], []);
    internal static DaggerfallQuestResourceBinding UniqueItem(ulong itemId) => new(DaggerfallQuestResourceBindingKind.Item, [], [itemId], [], []);
    internal static DaggerfallQuestResourceBinding Stack(DaggerfallItemOwnerSave owner, string stackId) => new(DaggerfallQuestResourceBindingKind.Item, [], [], [new(owner, stackId)], []);
    internal static DaggerfallQuestResourceBinding Place(DaggerfallSiteIdSave place) => new(DaggerfallQuestResourceBindingKind.Place, [], [], [], [place]);
    internal static DaggerfallQuestResourceBinding Placed(DaggerfallPlacedItem item) => item.UniqueId is { } unique ? UniqueItem(unique)
        : Stack(new(item.Owner.Scope, item.Owner.Id), item.Stack!.Value);

    /// <summary>The bound stacks by their live owners, as Items places them.</summary>
    internal (DaggerfallItemOwner Owner, string StackId)[] StackOwners => [.. Stacks.Select(stack => (new DaggerfallItemOwner(stack.Owner.Scope, stack.Owner.Id), stack.StackId))];

    /// <summary>The binding once Items moved its stacks into a new pile; a unique item's binding names no owner.</summary>
    internal DaggerfallQuestResourceBinding MovedTo(long? pile) => pile is not { } id || UniqueItemIds.Length > 0 ? this : this with
        { Stacks = Stacks.Select(stack => stack with { Owner = new("ground", id) }).Distinct().ToArray() };

    /// <summary>Normalizes the source place's exact building through the admitted directory.</summary>
    internal static DaggerfallQuestResourceBinding PlaceBuilding(DaggerfallSiteContext sites, int mapId, int buildingKey)
    {
        DaggerfallSiteRecord[] matches = [.. sites.Records.Where(site => site.MapId == mapId)];
        if (matches.Length != 1)
            throw new ArgumentException($"Quest building map {mapId} resolves to {matches.Length} admitted locations.");
        const int originBuildingKey = 1 << 24;
        if (buildingKey <= 0 || buildingKey > originBuildingKey)
            throw new ArgumentException($"Quest building map {mapId} has invalid building key {buildingKey}.");
        DaggerfallSiteBuildingId placement = buildingKey == originBuildingKey ? new(0, 0, 0)
            : new(buildingKey >> 16, (buildingKey >> 8) & 255, buildingKey & 255);
        DaggerfallSiteBuildingSource source = sites.RequireBuildingSource(matches[0].Id, placement);
        return Place(new(matches[0].Id.Region, matches[0].Id.Index)) with
        { Building = new(source.Source.Id.SourceKey, source.Source.Id.Index, placement.BlockX, placement.BlockY) };
    }

    internal void Validate(string owner)
    {
        ArgumentNullException.ThrowIfNull(ActorIds);
        ArgumentNullException.ThrowIfNull(UniqueItemIds);
        ArgumentNullException.ThrowIfNull(Stacks);
        ArgumentNullException.ThrowIfNull(Places);
        if (PlaceSelection is { } selection && (Kind != DaggerfallQuestResourceBindingKind.Place
            || !Enum.IsDefined(selection.Kind) || selection.MapId < 0 || selection.MagicNumberIndex is < 0 or > 255
            || (selection.Kind == DaggerfallWorldProfileKind.Interior) != (Building is not null && selection.BuildingKey is > 0)
            || (selection.Kind != DaggerfallWorldProfileKind.Interior && selection.BuildingKey is not null)))
            throw new ArgumentException($"Quest resource '{owner}' has an invalid selected place.");
        if (Building is { } building)
        {
            if (Kind != DaggerfallQuestResourceBindingKind.Place || Places.Length != 1
                || string.IsNullOrWhiteSpace(building.SourceKey) || building.Index is < 0 or > 255
                || building.BlockX is < 0 or > 255 || building.BlockY is < 0 or > 255)
                throw new ArgumentException($"Quest resource '{owner}' has an invalid building claim.");
        }
        switch (Kind)
        {
            case DaggerfallQuestResourceBindingKind.Pending when ActorIds.Length == 0 && UniqueItemIds.Length == 0 && Stacks.Length == 0 && Places.Length == 0:
                break;
            case DaggerfallQuestResourceBindingKind.Actor when ActorIds.Length > 0 && UniqueItemIds.Length == 0 && Stacks.Length == 0 && Places.Length == 0 && ActorIds.All(id => id > 0):
            case DaggerfallQuestResourceBindingKind.Item when ActorIds.Length == 0 && Places.Length == 0 &&
                ((UniqueItemIds.Length == 1 && UniqueItemIds[0] > 0 && Stacks.Length == 0) || (UniqueItemIds.Length == 0 && Stacks.Distinct().Count() == Stacks.Length)):
            case DaggerfallQuestResourceBindingKind.Place when ActorIds.Length == 0 && UniqueItemIds.Length == 0 && Stacks.Length == 0 && Places.Length == 1:
                break;
            default:
                throw new ArgumentException($"Quest resource '{owner}' has an incompatible {Kind} binding.");
        }
        foreach (DaggerfallQuestStackBinding stack in Stacks)
        {
            ArgumentNullException.ThrowIfNull(stack);
            stack.Validate(owner);
        }
        foreach (DaggerfallSiteIdSave place in Places)
        {
            ArgumentNullException.ThrowIfNull(place);
            place.Validate($"quest resource '{owner}' place");
        }
    }
}

/// <summary>Current place identity; names, prices and other authored inputs stay in content.</summary>
internal sealed record DaggerfallQuestBuildingClaim(string SourceKey, int Index, int BlockX, int BlockY);

/// <summary>Durable state belonging to one declared resource.</summary>
internal sealed record DaggerfallQuestResourceState(string Symbol, DaggerfallQuestResourceBinding Binding, bool IsHidden = false, bool HasPlayerClicked = false)
{
    public bool DialogueVisible { get; init; } = true;
    [JsonRequired]
    public string[] DialogueLinks { get; init; } = [];
    public bool UseClicked { get; init; }
    [JsonRequired] public DaggerfallQuestFoeSpell[] FoeSpells { get; init; } = [];
    public DaggerfallQuestFoeRelations? FoeRelations { get; init; }
    public bool IsNpcDestroyed { get; init; }
    public bool IsQuestor { get; init; }
    public bool IsMuted { get; init; }
    public string? EscortFaceMedia { get; init; }
    public long EscortFaceOrder { get; init; }
    public bool FoeInjured { get; init; }
    public bool FoeDeathRequested { get; init; }
    [JsonRequired]
    public long[] DefeatedFoeIds { get; init; } = [];
    [JsonRequired]
    public long[] RemovedFoeIds { get; init; } = [];
    public DaggerfallCreatedItem? SelectedItem { get; init; }
    public DaggerfallQuestFoeSelection? SelectedFoe { get; init; }
    public DaggerfallQuestPersonSelection? SelectedPerson { get; init; }
    /// <summary>Actual selected display values outlive a consumed item or unloaded actor.</summary>
    public DaggerfallQuestResourceTextContext? Text { get; init; }
}

/// <summary>Symbols can name resources, tasks, or textual values, so they are not resource-restricted.</summary>
internal sealed record DaggerfallQuestSymbolState(string Symbol, string Value);

internal sealed record DaggerfallQuestInstanceSave(string InstanceId, string SourceFile, string DefinitionName,
    DaggerfallQuestLifecycle Lifecycle, string? Outcome, DaggerfallQuestResourceState[] Resources, DaggerfallQuestSymbolState[] Symbols)
{
    /// <summary>The live <see cref="RustyWorlds.Questing.Quest.Name"/> backing this instance while active.</summary>
    public string? WorldsQuestName { get; init; }
    /// <summary>Named stateful action/condition receipts (spawners, sounds, reward delivery, cast watchers, etc.).</summary>
    [JsonRequired]
    public DaggerfallQuestReceiptEntry[] Receipts { get; init; } = [];
    /// <summary>Precomputed starting clock durations in game seconds (for <c>=clock_</c> macros and limit deadlines).</summary>
    [JsonRequired]
    public Dictionary<string, long> ClockDurationsSeconds { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Keys of multi-tick actions currently ticking (e.g. <c>wait:s.08:0</c> for periodic foe spawners or delayed courier delivery).</summary>
    [JsonRequired]
    public string[] OngoingActions { get; init; } = [];
    /// <summary>The retained end-quest message id; presentation delivery remains with its owning action.</summary>
    public int? TerminalMessageId { get; init; }
    [JsonRequired]
    public DaggerfallQuestPlacementOperation[] Placements { get; init; } = [];
    /// <summary>The optional Daggerfall faction supplied by a quest giver; zero is the donor's unscoped value.</summary>
    public int FactionId { get; init; }
    public bool FactionSettled { get; init; }
    /// <summary>The explicit canonical quest giver, supplied by the accepting dialogue/service caller.</summary>
    public long? QuestorId { get; init; }
    /// <summary>The political play a seat's questgiver offered this quest as (#11121), or null for any other quest.</summary>
    public DaggerfallPoliticalPlay? Political { get; init; }
    /// <summary>The quest that invoked this child, if this was started by a run-quest operation.</summary>
    public string? ParentInstanceId { get; init; }
    /// <summary>Whether the retained terminal result satisfies a run-quest success branch.</summary>
    [JsonRequired]
    public bool? Succeeded { get; init; }
    /// <summary>Absolute game seconds when a terminal instance entered its one-week tombstone retention period.</summary>
    public long? TombstoneAtSeconds { get; init; }
    /// <summary>Absolute game seconds when the quest started, which dates a message read outside the journal.</summary>
    public long StartedAtSeconds { get; init; }

    internal void ValidateShape()
    {
        if (string.IsNullOrWhiteSpace(InstanceId) || string.IsNullOrWhiteSpace(SourceFile) || string.IsNullOrWhiteSpace(DefinitionName))
            throw new ArgumentException("A quest instance requires its stable identity and normalized definition reference.");
        if (!Enum.IsDefined(Lifecycle) || (Lifecycle == DaggerfallQuestLifecycle.Active
                ? Outcome is not null || Succeeded is false || TombstoneAtSeconds is not null
                : string.IsNullOrWhiteSpace(Outcome) || Succeeded is null
                    || (Lifecycle == DaggerfallQuestLifecycle.Tombstoned ? TombstoneAtSeconds is null or < 0 : TombstoneAtSeconds is not null)))
            throw new ArgumentException($"Quest instance '{InstanceId}' has an incompatible lifecycle/outcome.");
        if (QuestorId is <= 0 || FactionId < 0 || (ParentInstanceId is not null && string.IsNullOrWhiteSpace(ParentInstanceId)))
            throw new ArgumentException($"Quest instance '{InstanceId}' has invalid faction or parent state.");
        if (WorldsQuestName is not null && string.IsNullOrWhiteSpace(WorldsQuestName))
            throw new ArgumentException($"Quest instance '{InstanceId}' has an invalid Rusty Worlds quest name.");
        ArgumentNullException.ThrowIfNull(Resources);
        ArgumentNullException.ThrowIfNull(Symbols);
        ArgumentNullException.ThrowIfNull(Receipts);
        ArgumentNullException.ThrowIfNull(ClockDurationsSeconds);
        ArgumentNullException.ThrowIfNull(OngoingActions);
        if (TerminalMessageId is < 0)
            throw new ArgumentException($"Quest instance '{InstanceId}' has an invalid terminal message.");
        if (FactionSettled && Lifecycle == DaggerfallQuestLifecycle.Active)
            throw new ArgumentException("An active quest cannot have settled its terminal faction reputation.");
        if (Political is not null && (FactionId == 0 || QuestorId is null))
            throw new ArgumentException($"Political quest '{InstanceId}' needs the faction and questgiver it was offered by.");
        Political?.Validate();

        HashSet<string> receiptKeys = new(StringComparer.Ordinal);
        foreach (DaggerfallQuestReceiptEntry entry in Receipts)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ArgumentNullException.ThrowIfNull(entry.State);
            if (string.IsNullOrWhiteSpace(entry.Key) || !receiptKeys.Add(entry.Key))
                throw new ArgumentException($"Quest instance '{InstanceId}' has malformed or duplicate receipt key '{entry.Key}'.");
        }
        foreach ((string clockKey, long duration) in ClockDurationsSeconds)
            if (string.IsNullOrWhiteSpace(clockKey) || duration < 0)
                throw new ArgumentException($"Quest instance '{InstanceId}' has invalid clock duration for '{clockKey}'.");
        if (OngoingActions.Any(string.IsNullOrWhiteSpace) || OngoingActions.Distinct(StringComparer.Ordinal).Count() != OngoingActions.Length)
            throw new ArgumentException($"Quest instance '{InstanceId}' has malformed or duplicate ongoing action keys.");

        HashSet<string> resources = [];
        foreach (DaggerfallQuestResourceState resource in Resources)
        {
            ArgumentNullException.ThrowIfNull(resource);
            string symbol = Canonical(resource.Symbol, $"quest instance '{InstanceId}' resource");
            if (!resources.Add(symbol)) throw new ArgumentException($"Quest instance '{InstanceId}' binds resource '{symbol}' more than once.");
            ArgumentNullException.ThrowIfNull(resource.Binding);
            resource.Binding.Validate(symbol);
            ArgumentNullException.ThrowIfNull(resource.DialogueLinks);
            if (resource.DialogueLinks.Distinct(StringComparer.Ordinal).Count() != resource.DialogueLinks.Length
                || resource.DialogueLinks.Any(link => link == symbol || !Resources.Any(other => other.Symbol == link && other.DialogueLinks.Contains(symbol))))
                throw new ArgumentException($"Quest resource '{symbol}' has invalid dialogue links.");
            if (resource.FoeRelations is { } relation && (resource.SelectedFoe is null || relation.Actors is null || relation.Actors.Any(value => value is null || value.Team < 0 || !resource.Binding.ActorIds.Contains(value.ActorId))
                || relation.Actors.Select(value => value.ActorId).Distinct().Count() != relation.Actors.Length || relation.ReleasedRestraint is null
                || relation.ReleasedRestraint.Distinct().Count() != relation.ReleasedRestraint.Length
                || relation.ReleasedRestraint.Any(id => !resource.Binding.ActorIds.Contains(id)) || !relation.Restrained && relation.ReleasedRestraint.Length != 0))
                throw new ArgumentException($"Quest resource '{symbol}' has invalid foe relation policy.");
            ArgumentNullException.ThrowIfNull(resource.FoeSpells);
            if (resource.FoeSpells.Any(spell => spell is null || resource.SelectedFoe is null || string.IsNullOrWhiteSpace(spell.Key)
                || spell.SourceLine <= 0 || spell.DeliveredActors is null || spell.DeliveredActors.Distinct().Count() != spell.DeliveredActors.Length
                || spell.DeliveredActors.Any(id => !resource.Binding.ActorIds.Contains(id))))
                throw new ArgumentException("Quest foe spell queue has invalid source or recipient state.");
            ArgumentNullException.ThrowIfNull(resource.DefeatedFoeIds);
            ArgumentNullException.ThrowIfNull(resource.RemovedFoeIds);
            if (resource.FoeInjured && resource.Binding.ActorIds.Length == 0
                || resource.DefeatedFoeIds.Distinct().Count() != resource.DefeatedFoeIds.Length || resource.RemovedFoeIds.Distinct().Count() != resource.RemovedFoeIds.Length
                || resource.DefeatedFoeIds.Concat(resource.RemovedFoeIds).Any(id => id <= 0 || !resource.Binding.ActorIds.Contains(id))
                || resource.SelectedFoe is null && (resource.FoeInjured || resource.FoeDeathRequested || resource.DefeatedFoeIds.Length > 0 || resource.RemovedFoeIds.Length > 0))
                throw new ArgumentException($"Quest resource '{symbol}' has incompatible foe lifecycle state.");
            if (resource.IsNpcDestroyed && resource.SelectedPerson is null) throw new ArgumentException($"Quest resource '{symbol}' carries NPC destruction without a Person.");
            if ((resource.IsQuestor || resource.IsMuted) && resource.SelectedPerson is null
                || (resource.EscortFaceMedia is null ? resource.EscortFaceOrder != 0 : resource.EscortFaceOrder <= 0)
                || resource.EscortFaceMedia is not null && (string.IsNullOrWhiteSpace(resource.EscortFaceMedia) || resource.SelectedPerson is null && resource.SelectedFoe is null)
                || Lifecycle != DaggerfallQuestLifecycle.Active && (resource.IsQuestor || resource.IsMuted || resource.EscortFaceMedia is not null))
                throw new ArgumentException($"Quest resource '{symbol}' has invalid NPC overlay state.");
            if (resource.SelectedItem is { } item)
            {
                item.Metadata.Validate();
                if (resource.SelectedFoe is not null || resource.SelectedPerson is not null || item.Quantity == 0 || item.TemplateIndex is < 0 or > 287
                    || item.Item.Value != item.Metadata.ItemId || item.Metadata.QuestId is not null && (item.Metadata.QuestId != InstanceId || item.Metadata.QuestItemSymbol != symbol))
                    throw new ArgumentException($"Quest resource '{symbol}' has invalid selected item meaning.");
            }
            if (resource.SelectedFoe is { } foe && (resource.SelectedPerson is not null || string.IsNullOrWhiteSpace(foe.Definition) || foe.Count is < 1 or > 8))
                throw new ArgumentException($"Quest resource '{symbol}' has invalid selected foe meaning.");
            if (resource.SelectedPerson is { } person && (person.FactionId < 0 || string.IsNullOrWhiteSpace(person.Race)
                || person.Gender is not ("Male" or "Female") || person.HudFace is < 0 or > 9
                || string.IsNullOrWhiteSpace(person.DisplayName) || person.QuestorId is <= 0 || person.VampireClanFactionId is <= 0
                || person.CastId is not null && string.IsNullOrWhiteSpace(person.CastId)
                || person.OfficeFactionId is <= 0 || person.OfficeActorId is <= 0
                || person.Appearance is { } appearance && (appearance.Race != person.Race || appearance.Gender != person.Gender
                    || appearance.FactionId != person.FactionId || appearance.NameSeed != person.NameSeed
                    || appearance.BillboardArchive < 0 || appearance.BillboardRecord is < 0 or > 127)))
                throw new ArgumentException($"Quest resource '{symbol}' has invalid selected Person meaning.");
            if (resource.SelectedPerson?.Home is { } home)
            {
                if (home.Binding.Kind != DaggerfallQuestResourceBindingKind.Place || home.Text is null || resource.Text is null)
                    throw new ArgumentException($"Quest resource '{symbol}' has invalid Person home meaning.");
                home.Binding.Validate(symbol + ".home");
            }
            if (resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Pending && resource.SelectedItem is null && resource.SelectedFoe is null && resource.SelectedPerson is null)
                throw new ArgumentException($"Pending quest resource '{symbol}' has no selected meaning.");
        }
        ArgumentNullException.ThrowIfNull(Placements);
        HashSet<string> operations = new(StringComparer.Ordinal);
        foreach (var placement in Placements)
        {
            placement.Validate();
            if (!operations.Add(placement.Id) || !resources.Contains(placement.ResourceSymbol))
                throw new ArgumentException($"Quest instance '{InstanceId}' has a duplicate placement or missing resource.");
            if (DaggerfallQuestPlacements.Destination(Resources, placement.PlaceSymbol).PlaceSelection is null)
                throw new ArgumentException($"Quest placement '{placement.Id}' has no selected destination profile.");
            var resource = Resources.Single(value => Canonical(value.Symbol, "placement resource") == placement.ResourceSymbol);
            if (resource.SelectedItem is null && resource.SelectedFoe is null && resource.SelectedPerson is null)
                throw new ArgumentException($"Quest placement '{placement.Id}' has no selected resource meaning.");
            if (placement.Applied is not null && resource.Binding.Kind != (resource.SelectedItem is null
                    ? DaggerfallQuestResourceBindingKind.Actor : DaggerfallQuestResourceBindingKind.Item))
                throw new ArgumentException($"Quest placement '{placement.Id}' was applied without its actual world binding.");
        }

        HashSet<string> symbols = [];
        foreach (DaggerfallQuestSymbolState symbol in Symbols)
        {
            ArgumentNullException.ThrowIfNull(symbol);
            if (!symbols.Add(Canonical(symbol.Symbol, $"quest instance '{InstanceId}' symbol")) || symbol.Value is null)
                throw new ArgumentException($"Quest instance '{InstanceId}' has malformed or duplicate symbol state.");
        }
    }

    internal void Validate(DaggerfallDefinitions definitions, bool validateClockState = true)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ValidateShape();
        if (FactionId != 0 && !definitions.Factions.Factions.ContainsKey(FactionId))
            throw new ArgumentException($"Quest instance '{InstanceId}' refers to unknown faction {FactionId}.");
        if (!definitions.QuestSources.Quests.TryGetValue(SourceFile, out DaggerfallQuestSourceDefinition? definition))
            throw new ArgumentException($"Quest instance '{InstanceId}' refers to missing definition '{SourceFile}'.");
        if (definition.Disposition != DaggerfallQuestDisposition.Compiled)
            throw new ArgumentException($"Quest instance '{InstanceId}' refers to diagnosed definition '{SourceFile}'.");
        if (!string.Equals(definition.Name, DefinitionName, StringComparison.Ordinal))
            throw new ArgumentException($"Quest instance '{InstanceId}' definition '{DefinitionName}' is incompatible with '{SourceFile}'.");
        if (definitions.QuestSources.UnresolvedReferences.Any(reference => reference.SourceFile == SourceFile))
            throw new ArgumentException($"Quest instance '{InstanceId}' refers to '{SourceFile}', whose normalized resource references are unresolved.");
        Dictionary<string, DaggerfallQuestResourceDefinition> declarations = definitions.QuestSources.Resources
            .Where(value => value.SourceFile == SourceFile).ToDictionary(value => value.CanonicalId, StringComparer.Ordinal);
        foreach (DaggerfallQuestResourceState resource in Resources)
        {
            string symbol = Canonical(resource.Symbol, $"quest instance '{InstanceId}' resource");
            if (resource.EscortFaceMedia is { } face && !DaggerfallQuestInstances.EligibleEscortFaces(definitions, resource).Contains(face, StringComparer.Ordinal))
                throw new ArgumentException($"Quest resource '{symbol}' has incompatible selected escort face '{face}'.");
            if (!declarations.TryGetValue(symbol, out DaggerfallQuestResourceDefinition? declared))
                throw new ArgumentException($"Quest instance '{InstanceId}' refers to missing resource '{symbol}' in '{SourceFile}'.");
            var selectedKind = resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Pending
                ? resource.SelectedItem is not null ? DaggerfallQuestResourceBindingKind.Item : DaggerfallQuestResourceBindingKind.Actor
                : resource.Binding.Kind;
            if (selectedKind != BindingKind(declared.Kind))
                throw new ArgumentException($"Quest instance '{InstanceId}' binds resource '{symbol}' as {resource.Binding.Kind}, but '{SourceFile}' declares it as {declared.Kind}.");
            if (resource.SelectedItem is { } selectedItem)
            {
                if (declared.Kind != "item") throw new ArgumentException($"Quest resource '{symbol}' selects an item for a different declaration kind.");
                var item = definitions.RequireItem(new(selectedItem.Item.Value));
                if (item.Kind == DaggerfallItemKind.Fungible != selectedItem.Stackable)
                    throw new ArgumentException($"Quest resource '{symbol}' has incompatible selected item stack semantics.");
            }
            if (resource.SelectedFoe is { } selectedFoe)
            {
                if (declared.Kind != "foe") throw new ArgumentException($"Quest resource '{symbol}' selects a foe for a different declaration kind.");
                _ = definitions.RequireActor(new(selectedFoe.Definition));
                foreach (var spell in resource.FoeSpells)
                    if (!definitions.Magic.Spells.ContainsKey(spell.Key)) throw new ArgumentException($"Queued quest spell '{spell.Key}' is unavailable.");
            }
            if (resource.SelectedPerson is { } person)
            {
                if (declared.Kind != "person" || !definitions.Factions.Factions.ContainsKey(person.FactionId)
                    || !definitions.Catalogs.TryGetRace(person.Race, out _)
                    || person.VampireClanFactionId is int clan && (!definitions.Factions.Factions.TryGetValue(clan, out var faction) || faction.Type != 6)
                    || person.QuestorId is long questor && !resource.Binding.ActorIds.Contains(questor)
                    || person.CastId is { } castId && (!definitions.TryGetCastOrNoble(castId, out _)
                        || !resource.Binding.ActorIds.Contains(DaggerfallPeopleSlots.CastIndividualIdentity(castId)))
                    || person.OfficeFactionId is int officeFaction && !definitions.Factions.Factions.ContainsKey(officeFaction)
                    || person.OfficeActorId is long officeActor && !resource.Binding.ActorIds.Contains(officeActor))
                    throw new ArgumentException($"Quest resource '{symbol}' has incompatible selected Person meaning.");
            }
        }
        foreach (var resource in Resources)
            foreach (var binding in DaggerfallQuestPlaceAllocator.LocationBindings(resource))
            {
                binding.Validate(resource.Symbol);
                DaggerfallSiteId site = binding.Places[0].Require();
                var location = definitions.Locations.Records.SingleOrDefault(value => value.Id == site);
                if (location is null) throw new ArgumentException($"Quest resource '{resource.Symbol}' refers to missing site {site}.");
                if (binding.Building is { } claim && (location.Exterior is not { } exterior
                    || !exterior.Buildings.TryGetValue(new(claim.BlockX, claim.BlockY, claim.Index), out var building)
                    || building.Source.Id != new DaggerfallRmbBuildingId(claim.SourceKey, claim.Index)))
                    throw new ArgumentException($"Quest instance '{InstanceId}' resource '{resource.Symbol}' refers to missing building {claim.SourceKey}/{claim.Index} at site {site}, block {claim.BlockX}/{claim.BlockY}.");
                if (binding.PlaceSelection is { } selection && (location.MapId != selection.MapId
                    || binding.Building is { } selected && selection.BuildingKey != DaggerfallQuestPlaceAllocator.BuildingKey(new(selected.BlockX, selected.BlockY, selected.Index))))
                    throw new ArgumentException($"Quest instance '{InstanceId}' resource '{resource.Symbol}' has an incompatible selected map/building identity.");
            }
        if (validateClockState)
        {
            HashSet<string> knownLimits = new(definition.Worlds.Limits.Select(l => l.Name), StringComparer.Ordinal);
            foreach (string clockKey in ClockDurationsSeconds.Keys)
                if (!knownLimits.Contains(clockKey))
                    throw new ArgumentException($"Quest instance '{InstanceId}' has duration for unknown limit '{clockKey}'.");
        }
    }

    internal static string Canonical(string symbol, string owner)
    {
        if (string.IsNullOrWhiteSpace(symbol)) throw new ArgumentException($"{owner} needs a named symbol.");
        string value = symbol.Trim();
        if (value.Length >= 2 && value[0] == '_' && value[^1] == '_') value = value[1..^1];
        if (value.Length == 0) throw new ArgumentException($"{owner} needs a non-empty symbol.");
        return value.ToLowerInvariant();
    }

    private static DaggerfallQuestResourceBindingKind BindingKind(string kind) => kind.ToLowerInvariant() switch
    {
        "foe" or "person" => DaggerfallQuestResourceBindingKind.Actor,
        "item" => DaggerfallQuestResourceBindingKind.Item,
        "place" => DaggerfallQuestResourceBindingKind.Place,
        _ => throw new ArgumentException($"Quest resource declaration has unsupported kind '{kind}'."),
    };
}

internal sealed record DaggerfallQuestStartSave(string InstanceId, string SourceFile, string? ParentInstanceId, int FactionId)
{
    public long? QuestorId { get; init; }
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(InstanceId) || string.IsNullOrWhiteSpace(SourceFile) || FactionId < 0 || QuestorId is <= 0
            || (ParentInstanceId is not null && string.IsNullOrWhiteSpace(ParentInstanceId)))
            throw new ArgumentException("A pending quest start has invalid identity, source, parent, or faction state.");
    }
}

internal sealed record DaggerfallQuestInstancesSave(DaggerfallQuestInstanceSave[] Instances)
{
    public QuestsState? WorldsState { get; init; }
    public double PlaySeconds { get; init; }
    [JsonRequired] public DaggerfallQuestWorkPool WorkPool { get; init; } = DaggerfallQuestWorkPool.Empty;
    [JsonRequired] public string[] AcceptedOneTimeSources { get; init; } = [];
    [JsonRequired] public long OfferSequence { get; init; }
    [JsonRequired] public DaggerfallQuestOfferSave? PendingOffer { get; init; }

    [JsonRequired]
    public DaggerfallQuestMessagesSave Messages { get; init; } = new([], [], null);
    [JsonRequired]
    public DaggerfallQuestStartSave[] PendingStarts { get; init; } = [];
    /// <summary>The bounded finished-quest history, oldest first.</summary>
    [JsonRequired]
    public DaggerfallFinishedQuestSave[] Finished { get; init; } = [];

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(WorkPool); WorkPool.Validate();
        ArgumentNullException.ThrowIfNull(AcceptedOneTimeSources);
        if (!double.IsFinite(PlaySeconds) || PlaySeconds < 0)
            throw new ArgumentException("Saved quest play-seconds clock is invalid.");
        if (AcceptedOneTimeSources.Distinct(StringComparer.Ordinal).Count() != AcceptedOneTimeSources.Length)
            throw new ArgumentException("One-time quest history repeats a source.");
        ArgumentNullException.ThrowIfNull(Instances);
        ArgumentNullException.ThrowIfNull(Messages);
        ArgumentNullException.ThrowIfNull(PendingStarts);
        ArgumentNullException.ThrowIfNull(Finished);
        if (OfferSequence < 0 || PendingOffer is { } offer && (offer.Sequence <= 0 || offer.Sequence > OfferSequence
            || offer.Quest.Lifecycle != DaggerfallQuestLifecycle.Active || offer.Quest.QuestorId is null
            || offer.Quest.InstanceId != $"work:{offer.Sequence}" || Instances.Any(instance => instance.InstanceId == offer.Quest.InstanceId)))
            throw new ArgumentException("Saved quest offer has an invalid provider or identity.");
        PendingOffer?.Quest.ValidateShape();
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (DaggerfallQuestInstanceSave instance in Instances)
        {
            ArgumentNullException.ThrowIfNull(instance);
            if (!ids.Add(instance.InstanceId)) throw new ArgumentException($"Quest instance '{instance.InstanceId}' appears more than once.");
            instance.ValidateShape();
        }
        HashSet<string> pending = [];
        foreach (DaggerfallQuestStartSave start in PendingStarts)
        {
            ArgumentNullException.ThrowIfNull(start);
            start.Validate();
            if (!pending.Add(start.InstanceId) || ids.Contains(start.InstanceId))
                throw new ArgumentException($"Quest start '{start.InstanceId}' repeats an active or pending identity.");
        }
    }

    internal void Validate(DaggerfallDefinitions definitions)
    {
        Validate();
        foreach (string source in AcceptedOneTimeSources)
            if (!definitions.QuestSources.Catalog.Rows.Any(row => row.OneTime && source == row.Name + ".txt"))
                throw new ArgumentException($"One-time quest history names unavailable source '{source}'.");
        PendingOffer?.Quest.Validate(definitions);

        foreach (DaggerfallQuestInstanceSave instance in Instances)
            instance.Validate(definitions);
        foreach (DaggerfallQuestStartSave start in PendingStarts)
        {
            if (start.FactionId != 0 && !definitions.Factions.Factions.ContainsKey(start.FactionId))
                throw new ArgumentException($"Pending quest start '{start.InstanceId}' refers to unknown faction {start.FactionId}.");
            if (!definitions.QuestSources.Quests.TryGetValue(start.SourceFile, out DaggerfallQuestSourceDefinition? source)
                || source.Disposition != DaggerfallQuestDisposition.Compiled)
                throw new ArgumentException($"Pending quest start '{start.InstanceId}' refers to unavailable source '{start.SourceFile}'.");
        }
    }

    internal void ValidateBindings(IReadOnlySet<long> actorIds, DurableIdentityAllocator identities, IReadOnlySet<(int Region, int Index)> locations,
        IReadOnlyDictionary<(string Scope, long OwnerId, string StackId), DaggerfallStackSave> stacks, IReadOnlyDictionary<ulong, DaggerfallUniqueSave> items,
        IReadOnlyDictionary<long, string> custody, IReadOnlyDictionary<long, DaggerfallNpcEntry> npcs, DaggerfallDefinitions definitions, IReadOnlySet<long>? banishedActors = null)
    {
        ArgumentNullException.ThrowIfNull(actorIds);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(stacks);
        if (WorkPool.Contacts.Any(contact => !npcs.ContainsKey(contact.Npc)))
            throw new ArgumentException("Quest work contact names a missing NPC.");
        foreach (var item in items.Values) ValidateQuestItemReference(item.ItemId, item.Metadata);
        foreach (var stack in stacks.Values) ValidateQuestItemReference(stack.ItemId, stack.Metadata);
        foreach (DaggerfallQuestInstanceSave instance in PendingOffer is { } pending ? Instances.Append(pending.Quest) : Instances)
        foreach (DaggerfallQuestResourceState resource in instance.Resources)
        {
            switch (resource.Binding.Kind)
            {
                case DaggerfallQuestResourceBindingKind.Actor:
                    bool person = definitions.QuestSources.Resources.Any(declaration => declaration.SourceFile == instance.SourceFile
                        && declaration.CanonicalId == DaggerfallQuestInstanceSave.Canonical(resource.Symbol, "Person binding") && declaration.Kind == "person");
                    if (person && resource.Binding.ActorIds.Length != 1)
                        throw new ArgumentException($"Quest Person '{resource.Symbol}' requires exactly one NPC identity.");
                    foreach (long actorId in resource.Binding.ActorIds)
                    {
                        if (person)
                        {
                            bool isCast = resource.SelectedPerson?.CastId is { } castId
                                && actorId == DaggerfallPeopleSlots.CastIndividualIdentity(castId);
                            bool isBoundWorldActor = resource.SelectedPerson?.QuestorId == actorId
                                || resource.SelectedPerson?.OfficeActorId == actorId
                                || isCast;
                            if (!npcs.TryGetValue(actorId, out var npc))
                            {
                                if (!isCast)
                                    throw new ArgumentException($"Quest Person '{resource.Symbol}' requires a registered NPC identity, not actor {actorId}.");
                            }
                            else if (!isBoundWorldActor && (DaggerfallNpcKind)npc.Kind != DaggerfallNpcKind.Questor)
                            {
                                throw new ArgumentException($"Generated quest Person '{resource.Symbol}' requires a Questor NPC identity.");
                            }
                        }
                        if (!person && resource.RemovedFoeIds.Contains(actorId))
                        {
                            if (actorIds.Contains(actorId) || identities.Classify(new(DurableIdentityKind.Actor, checked((ulong)actorId))) != DurableIdentityClassification.Removed && banishedActors?.Contains(actorId) != true)
                                throw new ArgumentException($"Removed quest foe {actorId} requires its canonical retired identity.");
                        }
                        else if (!person && !actorIds.Contains(actorId)) throw new ArgumentException($"Quest instance '{instance.InstanceId}' resource '{resource.Symbol}' refers to missing actor {actorId}.");
                    }
                    break;
                case DaggerfallQuestResourceBindingKind.Item:
                    if (resource.Binding.UniqueItemIds.Length == 1)
                    {
                        ulong itemId = resource.Binding.UniqueItemIds[0];
                        DurableIdentityClassification identity = identities.Classify(new DurableIdentityReference(DurableIdentityKind.Item, itemId));
                        if (identity is not (DurableIdentityClassification.Live or DurableIdentityClassification.Removed))
                            throw new ArgumentException($"Quest instance '{instance.InstanceId}' resource '{resource.Symbol}' refers to non-live unique item {itemId}.");
                        if (identity == DurableIdentityClassification.Live && resource.SelectedItem is not null)
                        {
                            if (!items.TryGetValue(itemId, out var item)) throw new ArgumentException($"Quest item {itemId} has no actual inventory owner.");
                            ValidateItemRelation(instance, resource, item.ItemId, item.Metadata, custody);
                        }
                    }
                    else
                    {
                        foreach (DaggerfallQuestStackBinding stack in resource.Binding.Stacks)
                        {
                            if (!stacks.TryGetValue((stack.Owner.Scope, stack.Owner.Id, stack.StackId), out var item))
                                throw new ArgumentException($"Quest instance '{instance.InstanceId}' resource '{resource.Symbol}' refers to missing item stack '{stack.StackId}' for {stack.Owner.Scope} {stack.Owner.Id}.");
                            if (resource.SelectedItem is not null) ValidateItemRelation(instance, resource, item.ItemId, item.Metadata, custody);
                        }
                    }
                    break;
                case DaggerfallQuestResourceBindingKind.Place:
                    DaggerfallSiteId site = resource.Binding.Places[0].Require();
                    if (!locations.Contains((site.Region, site.Index)))
                        throw new ArgumentException($"Quest instance '{instance.InstanceId}' resource '{resource.Symbol}' refers to missing place {site.Region}:{site.Index}.");
                    break;
            }
        }
    }

    private void ValidateQuestItemReference(string itemId, DaggerfallItemMetadataSave metadata)
    {
        if (metadata.QuestId is null) return;
        var quest = Instances.SingleOrDefault(value => value.InstanceId == metadata.QuestId);
        if (quest is null) return;
        var resource = quest.Resources.SingleOrDefault(value => value.Symbol == DaggerfallQuestInstanceSave.Canonical(metadata.QuestItemSymbol!, "item provenance"))
            ?? throw new ArgumentException($"Item refers to unknown quest resource '{metadata.QuestItemSymbol}'.");
        if (resource.Binding.Kind is not (DaggerfallQuestResourceBindingKind.Item or DaggerfallQuestResourceBindingKind.Pending)
            || resource.SelectedItem is { } prototype && prototype.Item.Value != itemId)
            throw new ArgumentException("Item quest provenance does not name its actual Item resource.");
    }

    private static void ValidateItemRelation(DaggerfallQuestInstanceSave instance, DaggerfallQuestResourceState resource,
        string itemId, DaggerfallItemMetadataSave metadata, IReadOnlyDictionary<long, string> custody)
    {
        var prototype = resource.SelectedItem!;
        bool linked = metadata.QuestId == instance.InstanceId && metadata.QuestItemSymbol == DaggerfallQuestInstanceSave.Canonical(resource.Symbol, "item binding");
        bool permanent = prototype.Metadata.QuestId is null && metadata.QuestId is null && metadata.QuestItemSymbol is null;
        if (itemId != prototype.Item.Value || !linked && !permanent
            || metadata.Owner.Scope == "quest" && (!custody.TryGetValue(metadata.Owner.Id, out var owner) || owner != instance.InstanceId))
            throw new ArgumentException($"Quest resource '{resource.Symbol}' does not match its actual item provenance or custody owner.");
    }
}

/// <summary>Mutable runtime representation of one quest; save DTOs are captured only at explicit boundaries.</summary>
internal sealed class DaggerfallQuestRuntimeInstance
{
    internal DaggerfallQuestRuntimeInstance(DaggerfallQuestInstanceSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        InstanceId = saved.InstanceId;
        SourceFile = saved.SourceFile;
        DefinitionName = saved.DefinitionName;
        Lifecycle = saved.Lifecycle;
        Outcome = saved.Outcome;
        WorldsQuestName = saved.WorldsQuestName;
        Resources = CopyResources(saved.Resources);
        Symbols = [.. saved.Symbols];
        Receipts = saved.Receipts.ToDictionary(e => e.Key, e => e.State.Copy(), StringComparer.Ordinal);
        ClockDurationsSeconds = new Dictionary<string, long>(saved.ClockDurationsSeconds, StringComparer.Ordinal);
        OngoingActions = [.. saved.OngoingActions];
        TerminalMessageId = saved.TerminalMessageId;
        FactionId = saved.FactionId;
        FactionSettled = saved.FactionSettled;
        QuestorId = saved.QuestorId;
        Political = saved.Political;
        ParentInstanceId = saved.ParentInstanceId;
        Succeeded = saved.Succeeded;
        TombstoneAtSeconds = saved.TombstoneAtSeconds;
        StartedAtSeconds = saved.StartedAtSeconds;
        Placements = [.. saved.Placements];
    }

    internal string InstanceId { get; }
    internal string SourceFile { get; }
    internal string DefinitionName { get; }
    internal DaggerfallQuestLifecycle Lifecycle { get; set; }
    internal string? Outcome { get; set; }
    internal string? WorldsQuestName { get; set; }
    internal DaggerfallQuestResourceState[] Resources { get; set; }
    internal DaggerfallQuestPlacementOperation[] Placements { get; set; }
    internal DaggerfallQuestSymbolState[] Symbols { get; set; }
    internal Dictionary<string, DaggerfallQuestTaskOperationState> Receipts { get; }
    internal Dictionary<string, long> ClockDurationsSeconds { get; }
    internal List<string> OngoingActions { get; }
    internal int? TerminalMessageId { get; set; }
    internal int FactionId { get; }
    internal bool FactionSettled { get; set; }
    internal long? QuestorId { get; }
    internal DaggerfallPoliticalPlay? Political { get; }
    internal string? ParentInstanceId { get; }
    internal bool? Succeeded { get; set; }
    internal long? TombstoneAtSeconds { get; set; }
    internal long StartedAtSeconds { get; }

    internal DaggerfallQuestTaskOperationState GetReceipt(string key) =>
        Receipts.TryGetValue(key, out DaggerfallQuestTaskOperationState? value) ? value : new(null, null);

    internal void SetReceipt(string key, DaggerfallQuestTaskOperationState state) => Receipts[key] = state;

    internal DaggerfallQuestInstanceSave Capture() => new(InstanceId, SourceFile, DefinitionName, Lifecycle, Outcome,
        CopyResources(Resources),
        [.. Symbols])
    {
        WorldsQuestName = WorldsQuestName,
        Receipts = [.. Receipts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new DaggerfallQuestReceiptEntry(kv.Key, kv.Value.Copy()))],
        ClockDurationsSeconds = new Dictionary<string, long>(ClockDurationsSeconds, StringComparer.Ordinal),
        OngoingActions = [.. OngoingActions],
        TerminalMessageId = TerminalMessageId,
        FactionId = FactionId,
        FactionSettled = FactionSettled,
        QuestorId = QuestorId,
        Political = Political,
        Placements = [.. Placements],
        ParentInstanceId = ParentInstanceId,
        Succeeded = Succeeded,
        TombstoneAtSeconds = TombstoneAtSeconds,
        StartedAtSeconds = StartedAtSeconds,
    };

    private static DaggerfallQuestResourceState[] CopyResources(IEnumerable<DaggerfallQuestResourceState> resources) =>
        resources.Select(resource => resource with
        {
            DialogueLinks = [.. resource.DialogueLinks],
            FoeRelations = resource.FoeRelations?.Copy(),
            FoeSpells = [.. resource.FoeSpells.Select(spell => spell with { DeliveredActors = [.. spell.DeliveredActors] })],
            Binding = CopyBinding(resource.Binding), DefeatedFoeIds = [.. resource.DefeatedFoeIds], RemovedFoeIds = [.. resource.RemovedFoeIds],
            SelectedPerson = resource.SelectedPerson is { Home: { } home } person
                ? person with { Home = home with { Binding = CopyBinding(home.Binding) } } : resource.SelectedPerson,
        }).ToArray();

    private static DaggerfallQuestResourceBinding CopyBinding(DaggerfallQuestResourceBinding binding) => binding with
    { ActorIds = [.. binding.ActorIds], UniqueItemIds = [.. binding.UniqueItemIds], Stacks = [.. binding.Stacks], Places = [.. binding.Places] };
}

/// <summary>Session-owned quest instances powered directly by <see cref="RustyWorlds.Questing.Quests"/>.</summary>
internal sealed partial class DaggerfallQuestInstances : IDaggerfallWorldsQuestActions
{
    private readonly DaggerfallDefinitions _definitions;
    private readonly IRandomService _random;
    private readonly DaggerfallQuestRuntimeAdmission? _admission;
    private readonly DaggerfallDisabledQuestSelection? _disabledSelection;
    private readonly IReadOnlyDictionary<string, DaggerfallWorldsQuestDocument> _documentsBySource;
    private readonly IReadOnlyDictionary<string, DaggerfallWorldsQuestDocument> _documentsByName;
    private readonly QuestKind[] _worldsKinds;
    private Quests _worldsQuests;
    private readonly Dictionary<string, DaggerfallQuestRuntimeInstance> _instances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DaggerfallQuestRuntimeInstance> _instancesByWorldsName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DaggerfallQuestStartSave> _pendingStarts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingEvents = new(StringComparer.Ordinal);
    private DaggerfallQuestRuntimeInstance? _startingInstance;
    private DaggerfallVariableStore? _activeVariables;
    private DaggerfallCalendar _activeCalendar;
    private double _activeElapsedSeconds;
    private double _playSeconds;
    private DaggerfallQuestRuntime? _runtime;
    private DaggerfallQuestItems? _items;
    private readonly HashSet<long> _deadActors = [];
    private Func<long, bool>? _isActorDead;

    internal void BindItems(DaggerfallQuestItems items) => _items = items;
    internal void BindActorLossQuery(Func<long, bool> isActorDead) => _isActorDead = isActorDead;

    /// <summary>Records an actor death so <c>QuestLoss</c> (<c>actor-died</c>) immediately evaluates held <c>Person</c> parts.</summary>
    internal void ObserveActorDied(long actorId)
    {
        if (actorId <= 0) return;
        _deadActors.Add(actorId);
        bool affectsActive = _instances.Values.Any(instance =>
            instance.Lifecycle == DaggerfallQuestLifecycle.Active
            && (instance.QuestorId == actorId
                || instance.Resources.Any(r => r.SelectedPerson is not null && r.Binding.ActorIds.Contains(actorId))));
        if (!affectsActive) return;
        _pendingEvents.Add(DaggerfallWorldsQuestEvents.ActorDied);
        if (_taskPassDepth == 0 && _activeVariables is not null)
        {
            double nowHours = CurrentNowHours;
            DrainPendingEvents(nowHours);
            SyncClosedWorldsQuests();
            TombstoneAndCleanup(_activeCalendar.ToAbsoluteSeconds());
        }
    }

    /// <summary>Notifies the live quest runner that a bound quest item was lost so <c>QuestLoss</c> (<c>item-lost</c>) evaluates.</summary>
    internal void ObserveItemLost()
    {
        _pendingEvents.Add(DaggerfallWorldsQuestEvents.ItemLost);
        if (_taskPassDepth == 0 && _activeVariables is not null)
        {
            double nowHours = CurrentNowHours;
            DrainPendingEvents(nowHours);
            SyncClosedWorldsQuests();
            TombstoneAndCleanup(_activeCalendar.ToAbsoluteSeconds());
        }
    }
    internal bool HasItem(string instanceId, string symbol) => Items.Have(Active(instanceId), symbol);
    internal DaggerfallQuestItemResult GrantItem(string instanceId, string symbol) => Items.Get(Active(instanceId), symbol);
    internal DaggerfallQuestItemResult TakeItem(string instanceId, string symbol) => Items.Take(Active(instanceId), symbol);
    internal DaggerfallQuestItemResult MakeItemPermanent(string instanceId, string symbol) => Items.MakePermanent(Active(instanceId), symbol);
    internal int? ItemUsedMessage(string instanceId, string symbol) => ItemUsedMessage(Active(instanceId), symbol);

    /// <summary>Resolves retained source letter-use text for the item-use executor without publishing it.</summary>
    internal int? ItemUsedMessage(DaggerfallQuestRuntimeInstance instance, string symbol)
    {
        string canonical = DaggerfallQuestInstanceSave.Canonical(symbol, "item message");
        var declaration = _definitions.QuestSources.Resources.SingleOrDefault(value => value.SourceFile == instance.SourceFile && value.Kind == "item" && value.CanonicalId == canonical)
            ?? throw new ArgumentException($"Quest '{instance.SourceFile}' has no Item '{symbol}'.");
        return ResolveItemMessage(instance, declaration.Item?.UsedMessage);
    }

    private int? ResolveItemMessage(DaggerfallQuestRuntimeInstance instance, string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference == "0") return null;
        if (!Messages.TryResolveMessage(instance, int.TryParse(reference, NumberStyles.None, CultureInfo.InvariantCulture, out int direct) ? direct : null, reference, out int message, out var diagnostic))
            throw new ArgumentException($"Quest item message in '{instance.SourceFile}': {diagnostic}");
        return message;
    }

    private Func<DaggerfallSiteId, long>? _travelMinutes;
    private Func<DaggerfallQuestRuntimeInstance, DaggerfallQuestMessageContext> _textContext = _ => DaggerfallQuestMessageContext.Empty;
    private Action<string, string>? _appendNote;
    private Action<string>? _removeCarriedQuestItems;
    private Action<IReadOnlyList<long>>? _returnPlacedPeople;
    private DaggerfallQuestPlaceAllocator? _placeAllocator;
    private DaggerfallQuestPersonAllocator? _personAllocator;
    private DaggerfallQuestResourceAllocator? _resourceAllocator;
    private const long TombstoneRetentionSeconds = 7 * 24 * 60 * 60;

    internal DaggerfallQuestInstances(DaggerfallDefinitions definitions, IRandomService random, DaggerfallQuestRuntimeAdmission? admission = null, DaggerfallDisabledQuestSelection? disabledSelection = null)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _admission = admission;
        _disabledSelection = disabledSelection;
        Messages = new DaggerfallQuestMessages(definitions, random) { ResourceNamed = RevealDialogueResource };
        _documentsBySource = definitions.QuestSources.Quests.Values
            .Where(source => source.Disposition == DaggerfallQuestDisposition.Compiled)
            .ToDictionary(source => source.SourceFile, source => source.Worlds, StringComparer.Ordinal);
        _documentsByName = _documentsBySource.Values
            .ToDictionary(doc => doc.Name, StringComparer.Ordinal);
        _worldsKinds = [.. _documentsBySource.Values.OrderBy(d => d.Name, StringComparer.Ordinal).Select(doc => DaggerfallWorldsQuestBinder.Bind(doc, this))];
        _worldsQuests = new Quests(_worldsKinds, warn: message => System.Diagnostics.Trace.TraceWarning("RustyWorlds.Questing: " + message));
    }

    internal Quests WorldsQuests => _worldsQuests;
    internal IReadOnlyCollection<DaggerfallQuestInstanceSave> All => _instances.Values.Select(instance => instance.Capture()).ToArray();

    /// <summary>Every NPC durable ID currently referenced by active offers, work contacts, or quest instances without reading Rusty Worlds save state.</summary>
    internal IEnumerable<long> ReferencedNpcIds()
    {
        foreach (DaggerfallQuestWorkContact contact in _workPool.Contacts) yield return contact.Npc;
        if (PendingOffer?.Quest.QuestorId is long offerGiver) yield return offerGiver;
        foreach (DaggerfallQuestRuntimeInstance instance in _instances.Values)
        {
            if (instance.QuestorId is long qid) yield return qid;
            foreach (DaggerfallQuestResourceState resource in instance.Resources)
            {
                if (resource.SelectedPerson?.QuestorId is long pqid) yield return pqid;
                foreach (long aid in resource.Binding.ActorIds) yield return aid;
            }
        }
    }

    private double CurrentNowHours => (_calendar?.Invoke().ToAbsoluteSeconds() ?? _activeCalendar.ToAbsoluteSeconds()) / 3600d;

    private static string ReceiptKey(string stepName, string kind, int index) => $"{stepName}:{kind}:{index}";

    private DaggerfallWorldsQuestDocument Document(string sourceFile)
    {
        _admission?.RequireRunnable(sourceFile);
        return _documentsBySource.TryGetValue(sourceFile, out DaggerfallWorldsQuestDocument? doc)
            ? doc : throw new ArgumentException($"Quest source '{sourceFile}' has no admitted Worlds quest document.");
    }

    private Quest? WorldsQuest(DaggerfallQuestRuntimeInstance instance) =>
        instance.WorldsQuestName is string name ? _worldsQuests.Of(name) : null;

    private DaggerfallQuestRuntimeInstance InstanceFor(Quest quest)
    {
        if (_instancesByWorldsName.TryGetValue(quest.Name, out DaggerfallQuestRuntimeInstance? found)) return found;
        if (_startingInstance is not null && string.Equals(_startingInstance.DefinitionName, quest.Kind.Name, StringComparison.Ordinal))
            return _startingInstance;
        throw new InvalidOperationException($"RustyWorlds quest '{quest.Name}' ('{quest.Kind.Name}') has no matching Daggerfall quest runtime instance.");
    }

    private void EndWorldsQuest(Quest quest, string reason)
    {
        if (!quest.IsOpen) return;
        quest.SetFact("__end", reason);
        _worldsQuests.Tell(DaggerfallWorldsQuestEvents.WorldStateChanged);
        _worldsQuests.Look(CurrentNowHours);
    }

    internal bool HasOrdinaryWorkOffer(int factionId, bool playerIsMember, int playerLevel, int playerReputation, int playerRank,
        DaggerfallCharacterGender playerGender, int currentDay)
        => SelectOrdinaryWorkOffer(factionId, playerIsMember, playerLevel, playerReputation, playerRank, playerGender, currentDay) is not null;

    private DaggerfallQuestCatalogRow? SelectOrdinaryWorkOffer(int factionId, bool playerIsMember, int playerLevel, int playerReputation, int playerRank,
        DaggerfallCharacterGender playerGender, int currentDay)
    {
        var eligible = OrdinaryWorkPool(factionId, playerIsMember, playerLevel, playerReputation, playerRank, playerGender);
        if (eligible.Length == 0) return null;
        int selected = checked((int)_random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.quest.work-offer",
            $"day:{currentDay}:faction:{factionId}:level:{playerLevel}:rank:{playerRank}", 0, eligible.Length - 1)).Value);
        return eligible[selected];
    }

    private Func<DaggerfallQuestSourceDefinition, bool>? _officeOfferEligible;

    /// <summary>Checks whether an office-addressed quest in the ordinary offer pool can bind its target in the active region.</summary>
    internal void BindOfficeOfferEligibility(Func<DaggerfallQuestSourceDefinition, bool> eligible) => _officeOfferEligible = eligible;

    internal DaggerfallQuestCatalogRow[] OrdinaryWorkPool(int factionId, bool playerIsMember, int playerLevel, int playerReputation, int playerRank,
        DaggerfallCharacterGender playerGender)
    {
        DaggerfallFactionDefinition? faction = _definitions.Factions.Factions.GetValueOrDefault(factionId);
        if (faction is null) return [];
        var templeOwner = Guilds.DaggerfallConcreteGuildCatalog.All.FirstOrDefault(guild => guild.Kind == Guilds.DaggerfallConcreteGuildKind.Temple && guild.ParentFactionId == factionId);
        if (templeOwner is not null) faction = _definitions.Factions.Factions[templeOwner.FactionId];
        bool isGuild = faction.Type is 6 or 8 || Guilds.DaggerfallConcreteGuildCatalog.All.Any(guild => guild.FactionId == faction.Id);
        if (faction.Type == 8) { playerIsMember = false; playerRank = playerLevel; }
        string group = isGuild ? faction.GuildGroupName : faction.SocialGroupName;
        char temple = faction.Id switch { 82 or 21 => 'A', 84 or 22 => 'Z', 88 or 24 => 'R', 92 or 26 => 'T',
            94 or 27 => 'J', 98 or 29 => 'D', 106 or 33 => 'S', 36 or 35 => 'K', _ => '\0' };
        char[] membership = faction.GuildGroup == 17 && playerIsMember ? ['M', temple] : isGuild
            ? [playerIsMember ? 'M' : 'N']
            : ['N', playerGender == DaggerfallCharacterGender.Female ? 'F' : 'M'];

        return [.. _definitions.QuestSources.Catalog.Rows
            .Where(row => row.Active && row.Group.Equals(group, StringComparison.Ordinal)
                && row.Membership is { Length: 1 } value && membership.Contains(value[0])
                && (!isGuild
                    ? row.MinimumRequirement < 10 && row.MinimumRequirement <= playerLevel || row.MinimumRequirement <= playerReputation
                    : row.MinimumRequirement <= (row.RequirementKind == "reputation" ? playerReputation
                        : row.RequirementKind == "rank" ? playerRank : playerLevel)))
            .Where(row => _disabledSelection?.IsOrdinaryOffer(row.Name) != false)
            .Where(row => _definitions.QuestSources.Quests.TryGetValue(row.Name + ".txt", out DaggerfallQuestSourceDefinition? source)
                && source.Disposition == DaggerfallQuestDisposition.Compiled
                && (_admission?.IsRunnable(source.SourceFile) ?? true)
                && (_officeOfferEligible?.Invoke(source) ?? true)
                && OfferDocumentSupported(source.Worlds))
            .Where(row => !_acceptedOneTimeSources.Contains(row.Name + ".txt"))
            .Where(row => !_instances.Values.Any(instance => instance.SourceFile == row.Name + ".txt"
                && (instance.Lifecycle == DaggerfallQuestLifecycle.Active || row.OneTime))
                && (!row.OneTime || !Messages.Journal.Any(entry => entry.SourceFile == row.Name + ".txt")))
            .OrderBy(row => row.Name, StringComparer.Ordinal)];
    }

    /// <summary>A live resource owned by an active quest may not be replaced by an artifact.</summary>
    internal bool ProtectsActor(long actorId) => _instances.Values.Any(instance =>
        instance.Lifecycle == DaggerfallQuestLifecycle.Active
        && instance.Resources.Any(resource => resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Actor
            && resource.Binding.ActorIds.Contains(actorId)));
    internal bool ClaimsBuilding(DaggerfallSiteId site, DaggerfallSiteBuildingSource building) =>
        _instances.Values.Any(instance => instance.Lifecycle == DaggerfallQuestLifecycle.Active
            && instance.Resources.Any(resource => DaggerfallQuestPlaceAllocator.Claims(resource, site, building)));
    internal string? LearnedBuildingName(DaggerfallSiteId site, DaggerfallSiteBuildingSource building) =>
        DialogueResources().Where(value => value.Resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Place
            && DaggerfallQuestPlaceAllocator.Claims(value.Resource, site, building))
            .Select(value => value.Resource.Text?.Name).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));

    internal DaggerfallQuestMessages Messages { get; }

    private Action<DaggerfallQuestRuntimeInstance, DaggerfallQuestTaskOperation>? _diseaseAction;
    internal void BindDiseaseActions(Action<DaggerfallQuestRuntimeInstance, DaggerfallQuestTaskOperation> action) => _diseaseAction = action;
    private void DiseaseAction(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation) =>
        (_diseaseAction ?? throw new NotSupportedException("No quest disease owner is composed."))(instance, operation);
    private Func<bool>? _cureVampirism;
    internal void BindVampirismCure(Func<bool> cure) => _cureVampirism = cure;
    private bool CureVampirism() => (_cureVampirism ?? throw new NotSupportedException("No permanent vampire owner is composed."))();
    private Func<bool>? _cureLycanthropy;
    internal void BindLycanthropyCure(Func<bool> cure) => _cureLycanthropy = cure;
    private bool CureLycanthropy() => (_cureLycanthropy ?? throw new NotSupportedException("No permanent curse owner is composed."))();

    internal void BindRuntime(DaggerfallQuestRuntime runtime) => _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private Func<DaggerfallCalendar>? _calendar;
    internal void BindCalendar(Func<DaggerfallCalendar> calendar) => _calendar = calendar ?? throw new ArgumentNullException(nameof(calendar));
    internal void BindTextContext(Func<DaggerfallQuestRuntimeInstance, DaggerfallQuestMessageContext> context) =>
        _textContext = context ?? throw new ArgumentNullException(nameof(context));
    internal void BindPlaceAllocator(DaggerfallQuestPlaceAllocator allocator) => _placeAllocator = allocator ?? throw new ArgumentNullException(nameof(allocator));
    internal void BindPersonAllocator(DaggerfallQuestPersonAllocator allocator) => _personAllocator = allocator ?? throw new ArgumentNullException(nameof(allocator));
    internal void BindResourceAllocator(DaggerfallQuestResourceAllocator allocator) => _resourceAllocator = allocator ?? throw new ArgumentNullException(nameof(allocator));
    internal void BindNotebook(Action<string, string> appendNote) => _appendNote = appendNote ?? throw new ArgumentNullException(nameof(appendNote));
    internal void BindItemCleanup(Action<string> removeCarriedQuestItems) => _removeCarriedQuestItems = removeCarriedQuestItems ?? throw new ArgumentNullException(nameof(removeCarriedQuestItems));
    internal void BindPlacementRelease(Action<IReadOnlyList<long>> returnPlacedPeople) => _returnPlacedPeople = returnPlacedPeople ?? throw new ArgumentNullException(nameof(returnPlacedPeople));
    internal void BindTravelMinutes(Func<DaggerfallSiteId, long> travelMinutes) => _travelMinutes = travelMinutes ?? throw new ArgumentNullException(nameof(travelMinutes));

    private long ResolveTravelClockSeconds(IReadOnlyList<DaggerfallQuestResourceState> resources, string? destinationSymbol)
    {
        Func<DaggerfallSiteId, long> route = _travelMinutes
            ?? throw new NotSupportedException("Travel-derived quest clocks require the admitted route calculator.");
        var places = resources.Where(resource => destinationSymbol is null || resource.Symbol == destinationSymbol)
            .SelectMany(DaggerfallQuestPlaceAllocator.LocationBindings).ToArray();
        if (places.Length == 0)
            throw new NotSupportedException(destinationSymbol is null
                ? "Travel-derived quest clock has no bound Place resource."
                : $"Travel-derived quest clock has no bound Place resource '{destinationSymbol}'.");
        long totalMinutes = 0;
        foreach (DaggerfallQuestResourceBinding place in places)
        {
            DaggerfallSiteId site = place.Places[0].Require();
            long minutes = route(site);
            if (minutes < 0) throw new InvalidOperationException($"Travel-derived quest clock has a negative route to {site.Region}:{site.Index}.");
            totalMinutes = checked(totalMinutes + Math.Max(1440, minutes));
        }
        long seconds = DaggerfallTravelPolicy.ToQuestSeconds(totalMinutes);
        return destinationSymbol is null ? DaggerfallTravelPolicy.ReturnTripSeconds(seconds) : seconds;
    }

    internal DaggerfallQuestPresentation ReadPresentation(Func<DaggerfallQuestRuntimeInstance, DaggerfallQuestMessageContext> context, DaggerfallCalendar now)
    {
        ArgumentNullException.ThrowIfNull(context);
        DaggerfallQuestRenderedMessage[] deliveries = [.. Messages.Render(_instances.Values, context)];
        DaggerfallQuestPromptSave? pending = Messages.Pending;
        DaggerfallQuestRenderedMessage? prompt = pending is null ? null
            : deliveries.SingleOrDefault(delivery => delivery.Delivery == DaggerfallQuestMessageDelivery.Prompt
                && delivery.InstanceId == pending.InstanceId && delivery.MessageId == pending.MessageId);
        return new(deliveries, ReadJournal(context, now), prompt) { EscortFaces = EscortFaces(), Offer = ReadOffer() };
    }

    /// <summary>Starts the bundle's new-game quests, each active under its own new-game instance.</summary>
    internal void StartNewGame(IEnumerable<string> sourceFiles)
    {
        foreach (string sourceFile in sourceFiles)
        {
            DaggerfallQuestSourceDefinition source = _definitions.QuestSources.Resolve(sourceFile);
            Start(new("new-game:" + source.Name, sourceFile, source.Name, DaggerfallQuestLifecycle.Active, null, [], []));
        }
    }

    internal DaggerfallQuestInstanceSave Start(DaggerfallQuestInstanceSave instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (_disabledSelection?.IsSummonOnlySource(instance.SourceFile) == true)
            throw new ArgumentException($"Quest source '{instance.SourceFile}' requires an explicit Daedric summoning identity.", nameof(instance));
        return StartCore(instance);
    }

    internal DaggerfallQuestInstanceSave StartSummoned(string summoningIdentity, DaggerfallQuestInstanceSave instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        DaggerfallDisabledQuestSelection selection = _disabledSelection
            ?? throw new ArgumentException($"Daedric summoning identity '{summoningIdentity}' is unavailable in this session.", nameof(summoningIdentity));
        if (!selection.TryResolveSummon(summoningIdentity, out DaggerfallSummonQuestResolution? resolution)
            || !string.Equals(resolution!.SourceFile, instance.SourceFile, StringComparison.Ordinal))
            throw new ArgumentException($"Daedric summoning identity '{summoningIdentity}' does not select quest source '{instance.SourceFile}'.", nameof(summoningIdentity));
        return StartCore(instance);
    }

    internal DaggerfallQuestInstanceSave PrepareSummoned(string identity, DaggerfallQuestInstanceSave instance)
    {
        if (_disabledSelection is null || !_disabledSelection.TryResolveSummon(identity, out var resolution)
            || !resolution!.Runnable || resolution.SourceFile != instance.SourceFile)
            throw new ArgumentException($"Summoning quest '{identity}' is unavailable.");
        return PrepareCore(instance);
    }

    internal DaggerfallQuestInstanceSave AdmitPreparedSummoned(string identity, DaggerfallQuestInstanceSave instance)
    {
        if (_disabledSelection is null || !_disabledSelection.TryResolveSummon(identity, out var resolution)
            || !resolution!.Runnable || resolution.SourceFile != instance.SourceFile)
            throw new ArgumentException($"Summoning quest '{identity}' is unavailable.");
        instance.Validate(_definitions);
        return RegisterPrepared(instance);
    }

    internal (string Text, IReadOnlyList<string> Diagnostics) RenderPreparedOffer(DaggerfallQuestInstanceSave prepared, int message) =>
        RenderMessage(prepared, message, DaggerfallQuestMessageDelivery.Popup, 0);

    internal (string Text, IReadOnlyList<string> Diagnostics) RenderMessage(DaggerfallQuestInstanceSave quest, int message,
        DaggerfallQuestMessageDelivery delivery, int variant)
    {
        var instance = new DaggerfallQuestRuntimeInstance(quest);
        return Messages.RenderDelivery(instance, new(instance.InstanceId, message, delivery, variant), _textContext(instance));
    }

    private DaggerfallQuestInstanceSave StartCore(DaggerfallQuestInstanceSave instance) => RegisterPrepared(PrepareCore(instance));

    private DaggerfallQuestInstanceSave PrepareCore(DaggerfallQuestInstanceSave instance)
    {
        _admission?.RequireRunnable(instance.SourceFile);
        if (instance.Lifecycle != DaggerfallQuestLifecycle.Active)
            throw new ArgumentException("A newly started quest instance must be active.", nameof(instance));
        if (Messages.Journal.Any(entry => entry.InstanceId == instance.InstanceId && entry.SourceFile is not null))
            throw new ArgumentException($"Quest instance '{instance.InstanceId}' already owns a finished journal; reusing it would overwrite readable history.", nameof(instance));
        instance.Validate(_definitions, validateClockState: false);
        if (_resourceAllocator is not null)
        {
            List<DaggerfallQuestResourceState> selected = [.. instance.Resources];
            foreach (var declaration in _definitions.QuestSources.Resources
                .Where(value => value.SourceFile == instance.SourceFile && value.Kind is "item" or "foe").OrderBy(value => value.SourceLine))
                if (!selected.Any(resource => DaggerfallQuestInstanceSave.Canonical(resource.Symbol, "quest start resource") == declaration.CanonicalId))
                    selected.Add(_resourceAllocator.Allocate(instance.InstanceId, instance.FactionId, declaration));
            instance = instance with { Resources = [.. selected] };
            instance.Validate(_definitions, validateClockState: false);
        }
        if (_placeAllocator is not null)
        {
            List<DaggerfallQuestResourceState> resources = [.. instance.Resources];
            foreach (DaggerfallQuestResourceDefinition declared in _definitions.QuestSources.Resources
                .Where(value => value.SourceFile == instance.SourceFile && value.Kind == "place").OrderBy(value => value.SourceLine))
                if (!resources.Any(resource => DaggerfallQuestInstanceSave.Canonical(resource.Symbol, "quest start resource") == declared.CanonicalId))
                    resources.Add(_placeAllocator.Allocate(instance.InstanceId, declared, resources,
                        _instances.Values.Where(value => value.Lifecycle == DaggerfallQuestLifecycle.Active).SelectMany(value => value.Resources)));
            instance = instance with { Resources = [.. resources] };
            instance.Validate(_definitions, validateClockState: false);
        }
        if (_personAllocator is not null)
        {
            List<DaggerfallQuestResourceState> resources = [.. instance.Resources];
            foreach (var declaration in _definitions.QuestSources.Resources
                .Where(value => value.SourceFile == instance.SourceFile && value.Kind == "person").OrderBy(value => value.SourceLine))
                if (!resources.Any(resource => DaggerfallQuestInstanceSave.Canonical(resource.Symbol, "quest start resource") == declaration.CanonicalId))
                    resources.Add(_personAllocator.Allocate(instance, declaration, resources,
                        _instances.Values.Where(value => value.Lifecycle == DaggerfallQuestLifecycle.Active).SelectMany(value => value.Resources)));
            instance = instance with { Resources = [.. resources] };
            instance.Validate(_definitions, validateClockState: false);
        }
        if (instance.WorldsQuestName is not null)
            throw new ArgumentException("A newly started quest instance cannot supply a prior Rusty Worlds quest name.", nameof(instance));

        DaggerfallWorldsQuestDocument doc = Document(instance.SourceFile);
        Dictionary<string, long> durations = new(StringComparer.Ordinal);
        foreach (WorldsQuestLimitSpec limit in doc.Limits)
        {
            if (limit.IsDestinationClock) continue;
            long duration = limit.UsesTravelDuration
                ? ResolveTravelClockSeconds(instance.Resources, null)
                : limit.MaximumSeconds == limit.MinimumSeconds
                    ? limit.MinimumSeconds
                    : _random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.quest.clock", $"{instance.InstanceId}:{limit.Name}", limit.MinimumSeconds, limit.MaximumSeconds)).Value;
            durations[limit.Name] = duration;
        }

        DaggerfallQuestRuntimeInstance started = new(instance with
        {
            StartedAtSeconds = _calendar?.Invoke().ToAbsoluteSeconds() ?? instance.StartedAtSeconds,
            ClockDurationsSeconds = durations,
        });
        if (_worldRead is not null) InitializeWorldTriggers(started, doc);
        return started.Capture();
    }

    private DaggerfallQuestInstanceSave RegisterPrepared(DaggerfallQuestInstanceSave prepared)
    {
        DaggerfallQuestRuntimeInstance started = new(prepared);
        if (!_instances.TryAdd(started.InstanceId, started))
            throw new ArgumentException($"Quest instance '{started.InstanceId}' already exists.");
        DaggerfallWorldsQuestDocument doc = Document(started.SourceFile);
        double nowHours = started.StartedAtSeconds / 3600d;
        _startingInstance = started;
        Quest? worldsQuest;
        string? missing;
        try
        {
            worldsQuest = _worldsQuests.TryTake(doc.Name, nowHours, out missing);
        }
        finally
        {
            _startingInstance = null;
        }
        if (worldsQuest is null)
        {
            _instances.Remove(started.InstanceId);
            throw new InvalidOperationException($"RustyWorlds.Questing refused to start '{doc.Name}': missing part '{missing}'.");
        }
        started.WorldsQuestName = worldsQuest.Name;
        _instancesByWorldsName[worldsQuest.Name] = started;

        if (_definitions.QuestSources.Catalog.Rows.Any(row => row.OneTime && started.SourceFile == row.Name + ".txt"))
            _acceptedOneTimeSources.Add(started.SourceFile);
        foreach (var resource in started.Resources.Where(value => value.SelectedPerson is { Home: not null, QuestorId: null, CastId: null, OfficeActorId: null }))
            RequestPlacement(started.InstanceId, "person-home:" + DaggerfallQuestInstanceSave.Canonical(resource.Symbol, "Person home"), resource.Symbol,
                DaggerfallQuestInstanceSave.Canonical(resource.Symbol, "Person home") + ".home", automaticHome: true);
        return started.Capture();
    }

    internal void ShowMessage(string instanceId, int message) => Messages.Popup(Active(instanceId), message);

    internal DaggerfallQuestInstanceSave Complete(string instanceId, string outcome) => Transition(instanceId, DaggerfallQuestLifecycle.Completed, outcome);
    internal DaggerfallQuestInstanceSave Fail(string instanceId, string outcome) => Transition(instanceId, DaggerfallQuestLifecycle.Failed, outcome);

    /// <summary>Advances active quests once within the already-admitted session simulation step.</summary>
    internal void Advance(DaggerfallVariableStore variables, DaggerfallCalendar calendar, double elapsedSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(variables);
        _activeVariables = variables;
        _activeCalendar = calendar;
        _activeElapsedSeconds = elapsedSeconds;
        if (elapsedSeconds > 0) _playSeconds += elapsedSeconds;
        long now = calendar.ToAbsoluteSeconds();
        double nowHours = now / 3600d;

        TombstoneAndCleanup(now);
        AdmitPendingStarts();
        _taskPassDepth++;
        try
        {
            foreach (DaggerfallQuestRuntimeInstance instance in _instances.Values.ToArray())
                if (instance.Lifecycle == DaggerfallQuestLifecycle.Active)
                    AdmitQueuedFoeSpells(instance);

            if (_worldsQuests.NextPlayAt is double nextPlay && _playSeconds >= nextPlay)
                _worldsQuests.SettlePlayAt(_playSeconds);
            if (_worldsQuests.NextAt is double nextAt && nowHours >= nextAt)
                _worldsQuests.SettleAt(nowHours);

            _worldsQuests.Look(nowHours);
            DrainAmbientAndPendingEvents(nowHours);

            foreach (DaggerfallQuestRuntimeInstance instance in _instances.Values.ToArray())
            {
                if (instance.Lifecycle != DaggerfallQuestLifecycle.Active) continue;
                try
                {
                    if (Messages.Pending?.InstanceId == instance.InstanceId) continue;
                    TickOngoingActions(instance);
                    AdmitQueuedFoeItems(instance);
                }
                finally
                {
                    FinishTaskInteractions(instance);
                    instance.Resources = instance.Resources.Select(resource => resource with { HasPlayerClicked = false }).ToArray();
                }
            }
            DrainPendingEvents(nowHours);
            SyncClosedWorldsQuests();
        }
        finally { _taskPassDepth--; }
        TombstoneAndCleanup(now);
    }

    private int _taskPassDepth;

    /// <summary>Records a DOM prompt answer once, releases the held quest, and advances its target branch.</summary>
    internal bool ChoosePrompt(DaggerfallVariableStore variables, string instanceId, int messageId, string promptId, int choiceId)
    {
        ArgumentNullException.ThrowIfNull(variables);
        _activeVariables = variables;
        if (!_instances.TryGetValue(instanceId, out DaggerfallQuestRuntimeInstance? instance)
            || instance.Lifecycle != DaggerfallQuestLifecycle.Active) return false;
        return Messages.TryChoose(instanceId, messageId, promptId, choiceId,
            (prompt, choice) =>
            {
                ValidatePromptAndChoice(instance, Document(instance.SourceFile), prompt, choice);
                return () =>
                {
                    if (WorldsQuest(instance) is { IsOpen: true } wq)
                    {
                        wq.SetFact("prompt:" + prompt.TaskSymbol, choice.Target);
                        if (wq.IsHeld) _worldsQuests.Release(wq, CurrentNowHours);
                        _pendingEvents.Add(DaggerfallWorldsQuestEvents.PromptAnswered);
                        _pendingEvents.Add(DaggerfallWorldsQuestEvents.FactChanged);
                    }
                };
            }, out _, out _);
    }

    /// <summary>Consumes elapsed calendar time once through <see cref="Quests.SettleAt"/>.</summary>
    internal void AdvanceClocks(DaggerfallVariableStore variables, DaggerfallCalendar before, DaggerfallCalendar after)
    {
        ArgumentNullException.ThrowIfNull(variables);
        _activeVariables = variables;
        _activeCalendar = after;
        _activeElapsedSeconds = 0;
        bool nested = _taskPassDepth > 0;
        _taskPassDepth++;
        try
        {
            double afterHours = after.ToAbsoluteSeconds() / 3600d;
            _worldsQuests.SettleAt(afterHours);
            if (!nested)
            {
                DrainPendingEvents(afterHours);
                SyncClosedWorldsQuests();
            }
        }
        finally { _taskPassDepth--; }
        if (!nested) TombstoneAndCleanup(after.ToAbsoluteSeconds());
    }

    private void DrainAmbientAndPendingEvents(double nowHours)
    {
        if (_instances.Values.All(i => i.Lifecycle != DaggerfallQuestLifecycle.Active))
        {
            _pendingEvents.Clear();
            return;
        }
        string[] ambient =
        [
            DaggerfallWorldsQuestEvents.WorldStateChanged,
            DaggerfallWorldsQuestEvents.EnteredSite,
            DaggerfallWorldsQuestEvents.HourChanged,
            DaggerfallWorldsQuestEvents.InventoryChanged,
            DaggerfallWorldsQuestEvents.KilledFoe,
            DaggerfallWorldsQuestEvents.InjuredFoe,
            DaggerfallWorldsQuestEvents.ReputeChanged,
            DaggerfallWorldsQuestEvents.LevelChanged,
            DaggerfallWorldsQuestEvents.GlobalChanged,
            DaggerfallWorldsQuestEvents.FactChanged,
            DaggerfallWorldsQuestEvents.StepCame,
            DaggerfallWorldsQuestEvents.ActorDied,
            DaggerfallWorldsQuestEvents.ItemLost,
        ];
        foreach (string ev in ambient) _pendingEvents.Add(ev);
        DrainPendingEvents(nowHours);
    }

    private void DrainPendingEvents(double nowHours)
    {
        for (int pass = 0; pass < 8 && _pendingEvents.Count > 0; pass++)
        {
            string[] batch = [.. _pendingEvents];
            _pendingEvents.Clear();
            foreach (string ev in batch)
                _worldsQuests.Tell(ev);
            _worldsQuests.Look(nowHours);
        }
    }

    private void SyncClosedWorldsQuests()
    {
        foreach (DaggerfallQuestRuntimeInstance instance in _instances.Values)
        {
            if (instance.Lifecycle != DaggerfallQuestLifecycle.Active) continue;
            if (WorldsQuest(instance) is { IsOpen: false } wq)
            {
                instance.Lifecycle = DaggerfallQuestLifecycle.Ended;
                instance.Outcome = wq.End ?? "end quest";
                instance.Succeeded ??= false;
                instance.OngoingActions.Clear();
                ClearWorldLinks(instance);
                if (string.Equals(instance.Outcome, DaggerfallWorldsQuestEnds.CameToNothing, StringComparison.Ordinal))
                    Messages.Notice(instance, $"'{QuestTitle(instance.SourceFile)}' can no longer be completed.");
            }
        }
    }

    // ── IDaggerfallWorldsQuestActions ────────────────────────────────────────

    IEnumerable<string> IDaggerfallWorldsQuestActions.ResolvePartCandidates(Quest quest, WorldsQuestPartSpec part)
    {
        DaggerfallQuestRuntimeInstance instance = InstanceFor(quest);
        string fallback = $"{instance.InstanceId}:{part.Name}";
        DaggerfallQuestResourceState? resource = instance.Resources.SingleOrDefault(
            r => DaggerfallQuestInstanceSave.Canonical(r.Symbol, "part resource") == part.Name);
        if (resource is null) return [fallback];
        if (part.Kind == "place" && resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Place && resource.Binding.Places.Length == 1)
        {
            DaggerfallSiteId site = resource.Binding.Places[0].Require();
            string placeId = resource.Binding.Building is { } b
                ? $"place:{site.Region}:{site.Index}:{b.BlockX}:{b.BlockY}:{b.Index}"
                : $"place:{site.Region}:{site.Index}";
            return part.Shared ? [placeId] : [placeId, fallback];
        }
        if (part.Kind == "person" && resource.Binding.Kind == DaggerfallQuestResourceBindingKind.Actor && resource.Binding.ActorIds.Length > 0)
        {
            string npcId = $"npc:{resource.Binding.ActorIds[0]}";
            return part.Shared ? [npcId] : [npcId, fallback];
        }
        return [fallback];
    }

    bool IDaggerfallWorldsQuestActions.IsPartLost(Quest quest, WorldsQuestPartSpec part, string holderId)
    {
        DaggerfallQuestRuntimeInstance instance = InstanceFor(quest);
        DaggerfallQuestResourceState? resource = instance.Resources.SingleOrDefault(
            r => DaggerfallQuestInstanceSave.Canonical(r.Symbol, "part resource") == part.Name);
        if (resource is null) return false;
        if (part.Kind == "person")
        {
            if (resource.IsNpcDestroyed) return true;
            foreach (long actorId in resource.Binding.ActorIds)
            {
                if (_deadActors.Contains(actorId) || _isActorDead?.Invoke(actorId) == true)
                    return true;
                if (_placementNpcs is not null && _placementNpcs.TryGet(actorId, out DaggerfallNpc? npc)
                    && npc.Presence == DaggerfallNpcPresence.Removed)
                    return true;
            }
            return false;
        }
        if (part.Kind == "item")
            return _items is not null && !_items.IsBoundItemAlive(resource);
        return false;
    }

    string? IDaggerfallWorldsQuestActions.GiveBackPart(Quest quest, WorldsQuestPartSpec part, string holderId)
    {
        if (!_instancesByWorldsName.TryGetValue(quest.Name, out DaggerfallQuestRuntimeInstance? instance))
            return null;
        DaggerfallQuestResourceState? resource = instance.Resources.SingleOrDefault(
            r => DaggerfallQuestInstanceSave.Canonical(r.Symbol, "part resource") == part.Name);
        if (resource is null) return null;
        if (part.Kind == "person")
            DropPlacements(instance, placement => placement.ResourceSymbol == resource.Symbol);
        return null;
    }

    double IDaggerfallWorldsQuestActions.ComputeLimitUntil(Quest quest, WorldsQuestLimitSpec limit)
    {
        DaggerfallQuestRuntimeInstance instance = InstanceFor(quest);
        if (limit.Counts == "play-seconds")
        {
            long seconds = limit.MaximumSeconds == limit.MinimumSeconds
                ? limit.MaximumSeconds
                : _random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.quest.clock", $"{instance.InstanceId}:{limit.Name}", limit.MinimumSeconds, limit.MaximumSeconds)).Value;
            return _playSeconds + Math.Max(0, seconds);
        }
        if (!instance.ClockDurationsSeconds.TryGetValue(limit.Name, out long durationSeconds) || (limit.IsDestinationClock && durationSeconds == 0))
        {
            durationSeconds = limit.IsDestinationClock
                ? ResolveTravelClockSeconds(instance.Resources, limit.Name[1..])
                : limit.UsesTravelDuration
                    ? ResolveTravelClockSeconds(instance.Resources, null)
                    : limit.MaximumSeconds == limit.MinimumSeconds
                        ? limit.MaximumSeconds
                        : _random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.quest.clock", $"{instance.InstanceId}:{limit.Name}", limit.MinimumSeconds, limit.MaximumSeconds)).Value;
            instance.ClockDurationsSeconds[limit.Name] = durationSeconds;
        }
        return CurrentNowHours + (durationSeconds / 3600d);
    }

    bool IDaggerfallWorldsQuestActions.EvaluateCondition(Quest quest, WorldsQuestWaitSpec wait, WorldsQuestConditionSpec condition)
    {
        DaggerfallQuestRuntimeInstance instance = InstanceFor(quest);
        if (Messages.Pending?.InstanceId == instance.InstanceId) return false;
        int condIndex = wait.IndexOfCondition(condition);
        DaggerfallQuestTaskOperation op = DaggerfallWorldsQuestOps.FromCondition(condition, condIndex);
        string key = ReceiptKey(wait.Name, "cond", condIndex);
        DaggerfallQuestReceiptHolder holder = new(wait.Name, instance.GetReceipt(key));
        bool result;
        try
        {
            result = op.Kind switch
            {
                DaggerfallQuestTaskOperationKind.ClickedNpc or DaggerfallQuestTaskOperationKind.ClickedFoe => EvaluateActorClickCondition(quest, instance, wait, op),
                DaggerfallQuestTaskOperationKind.ClickedItem or DaggerfallQuestTaskOperationKind.TotingItem => CheckItemClick(instance, op),
                DaggerfallQuestTaskOperationKind.ItemUsed => CheckItemUsed(instance, op),
                DaggerfallQuestTaskOperationKind.DroppedAt => holder.Current.ItemDropped,
                DaggerfallQuestTaskOperationKind.HaveItem => Items.Have(instance, op.Targets[0]),
                DaggerfallQuestTaskOperationKind.InjuredFoe or DaggerfallQuestTaskOperationKind.KilledFoe => FoeTrigger(instance, op),
                DaggerfallQuestTaskOperationKind.PcAt or DaggerfallQuestTaskOperationKind.PcAtAny => PlayerAt(instance, op),
                DaggerfallQuestTaskOperationKind.WhenPcEnters or DaggerfallQuestTaskOperationKind.WhenPcExits => WorldTransition(op, holder),
                DaggerfallQuestTaskOperationKind.DailyFrom => IsWithinDailyWindow(_activeCalendar, condition.MinMinute ?? 0, condition.MaxMinute ?? 0),
                DaggerfallQuestTaskOperationKind.LevelCompleted => Runtime.IsLevelCompleted(condition.Count ?? 0),
                DaggerfallQuestTaskOperationKind.WhenAttributeLevel => Runtime.IsAttributeAtLeast(condition.Symbol!, condition.Count ?? 0),
                DaggerfallQuestTaskOperationKind.WhenSkillLevel => Runtime.IsSkillAtLeast(condition.Symbol!, condition.Count ?? 0),
                DaggerfallQuestTaskOperationKind.ReputeExceeds or DaggerfallQuestTaskOperationKind.WhenRepute => SocialAction(instance, op),
                DaggerfallQuestTaskOperationKind.WhenNpcAvailable => NpcAvailable(op, holder),
                DaggerfallQuestTaskOperationKind.CastSpellDo or DaggerfallQuestTaskOperationKind.CastEffectDo => MagicAction(instance, op, holder),
                DaggerfallQuestTaskOperationKind.Climate or DaggerfallQuestTaskOperationKind.Season or DaggerfallQuestTaskOperationKind.Weather => EnvironmentCondition(op, _activeCalendar),
                _ => false,
            };
        }
        catch (NotSupportedException error)
        {
            instance.SetReceipt(key, holder.Current with { UnavailableReason = error.Message });
            return false;
        }
        if (holder.Current != instance.GetReceipt(key)) instance.SetReceipt(key, holder.Current);
        return result;
    }

    private bool EvaluateActorClickCondition(Quest quest, DaggerfallQuestRuntimeInstance instance, WorldsQuestWaitSpec wait, DaggerfallQuestTaskOperation op)
    {
        DaggerfallQuestClickResult click = CheckActorClick(instance, op);
        if (click.Otherwise is { } otherwise)
        {
            quest.SetFact("otherwise:" + wait.Name, otherwise);
            _pendingEvents.Add(DaggerfallWorldsQuestEvents.FactChanged);
            return false;
        }
        return click.Triggered;
    }

    void IDaggerfallWorldsQuestActions.OnWaitTriggered(Quest quest, WorldsQuestWaitSpec wait, IReadOnlyList<WorldsQuestConditionSpec> matchedConditions)
    {
        DaggerfallQuestRuntimeInstance instance = InstanceFor(quest);
        if (wait.Closes is { Count: > 0 } closes) StopOngoingForSteps(instance, closes);
        foreach (WorldsQuestConditionSpec cond in matchedConditions)
        {
            if (cond.Kind is "step-logic" or "fact-equals") continue;
            int index = wait.IndexOfCondition(cond);
            DaggerfallQuestTaskOperation op = DaggerfallWorldsQuestOps.FromCondition(cond, index);
            switch (op.Kind)
            {
                case DaggerfallQuestTaskOperationKind.ClickedNpc:
                case DaggerfallQuestTaskOperationKind.ClickedFoe:
                    if (ResolveInteractionMessage(instance, op) is { } clickMsg) Messages.Popup(instance, clickMsg);
                    break;
                case DaggerfallQuestTaskOperationKind.ClickedItem:
                case DaggerfallQuestTaskOperationKind.TotingItem:
                    CommitItemClick(instance, op);
                    break;
                case DaggerfallQuestTaskOperationKind.ItemUsed:
                    CommitItemUsed(instance, op);
                    break;
                case DaggerfallQuestTaskOperationKind.DroppedAt:
                    if (op.MessageId is > 0 and int dropMsg) Messages.Popup(instance, dropMsg);
                    break;
                case DaggerfallQuestTaskOperationKind.InjuredFoe:
                case DaggerfallQuestTaskOperationKind.KilledFoe:
                    if (ResolveInteractionMessage(instance, op) is { } foeMsg) Messages.Popup(instance, foeMsg);
                    break;
            }
        }
        _pendingEvents.Add(DaggerfallWorldsQuestEvents.StepCame);
    }

    void IDaggerfallWorldsQuestActions.ExecuteAction(Quest quest, string stepName, WorldsQuestActionSpec action)
    {
        DaggerfallQuestRuntimeInstance instance = InstanceFor(quest);
        DaggerfallWorldsQuestDocument doc = Document(instance.SourceFile);
        (string scope, int actionIndex) = LocateAction(doc, stepName, action);
        if (scope == "limit")
        {
            WorldsQuestLimitSpec? lim = doc.Limits.FirstOrDefault(l => l.Name == stepName);
            if (lim?.Closes is { Count: > 0 } closes) StopOngoingForSteps(instance, closes);
        }
        bool completed = RunSingleAction(quest, instance, stepName, scope, actionIndex, action);
        string ongoingKey = $"{scope}:{stepName}:{actionIndex}";
        if (!completed && !instance.OngoingActions.Contains(ongoingKey))
            instance.OngoingActions.Add(ongoingKey);
    }

    bool IDaggerfallWorldsQuestActions.ReadGlobal(string globalName) =>
        _activeVariables?.ReadGlobal(globalName) ?? false;

    void IDaggerfallWorldsQuestActions.WriteGlobal(string globalName, bool value)
    {
        if (_activeVariables is null) return;
        if (_activeVariables.WriteGlobal(globalName, value))
            _pendingEvents.Add(DaggerfallWorldsQuestEvents.GlobalChanged);
    }

    void IDaggerfallWorldsQuestActions.OnQuestEnded(Quest quest, string endName)
    {
        DaggerfallQuestRuntimeInstance instance = InstanceFor(quest);
        if (instance.Lifecycle != DaggerfallQuestLifecycle.Active) return;
        instance.Lifecycle = DaggerfallQuestLifecycle.Ended;
        instance.Outcome = endName;
        instance.Succeeded ??= false;
        instance.OngoingActions.Clear();
    }

    private bool RunSingleAction(Quest quest, DaggerfallQuestRuntimeInstance instance, string stepName, string scope, int actionIndex, WorldsQuestActionSpec action)
    {
        if (action.Kind == "notify-expired")
        {
            WorldsQuestLimitSpec? limit = Document(instance.SourceFile).Limits.FirstOrDefault(l => l.Name == stepName);
            string why = limit?.Why is { Length: > 0 } reason ? reason : $"The deadline for '{QuestTitle(instance.SourceFile)}' has passed.";
            Messages.Notice(instance, why);
            return true;
        }
        if (action.Kind == "notify-step-came")
        {
            _pendingEvents.Add(DaggerfallWorldsQuestEvents.StepCame);
            return true;
        }
        DaggerfallQuestTaskOperation op = DaggerfallWorldsQuestOps.FromAction(action, actionIndex);
        string key = ReceiptKey(stepName, $"{scope}-act", actionIndex);
        DaggerfallQuestReceiptHolder holder = new(stepName, instance.GetReceipt(key));
        bool done = true;
        try
        {
            switch (op.Kind)
            {
                case DaggerfallQuestTaskOperationKind.Say:
                    if (op.MessageId is > 0 and int sayId) Messages.Popup(instance, sayId);
                    break;
                case DaggerfallQuestTaskOperationKind.Rumor:
                    if (op.MessageId is > 0 and int rumorId) Messages.Rumor(instance, rumorId);
                    break;
                case DaggerfallQuestTaskOperationKind.Journal:
                    if (op.MessageId is > 0 and int logId) Messages.Log(instance, logId, op.Step ?? 0, _activeCalendar.ToAbsoluteSeconds());
                    break;
                case DaggerfallQuestTaskOperationKind.RemoveJournal:
                    Messages.RemoveLog(instance, op.Step ?? 0);
                    break;
                case DaggerfallQuestTaskOperationKind.JournalNote:
                    if (op.MessageId is > 0 and int noteId)
                    {
                        var append = _appendNote ?? throw new InvalidOperationException("Quest journal notes require the session notebook owner.");
                        append($"quest-note/{Uri.EscapeDataString(instance.InstanceId)}/{Uri.EscapeDataString(stepName)}/{actionIndex}",
                            Messages.NoteText(instance, noteId, _textContext(instance)));
                    }
                    break;
                case DaggerfallQuestTaskOperationKind.Prompt:
                {
                    int msgId = Messages.ResolvePromptMessage(instance, op);
                    DaggerfallQuestPromptOption[] options = PromptChoices(op);
                    if (Messages.Prompt(instance, msgId, options, stepName, actionIndex) && !quest.IsHeld)
                        _worldsQuests.Hold(quest, "prompt:" + stepName, CurrentNowHours);
                    break;
                }
                case DaggerfallQuestTaskOperationKind.PickOneOf:
                {
                    string target = holder.Current.PickedTarget ?? PickOneTarget(instance, stepName, actionIndex, op.Targets);
                    holder.OperationState[0] = holder.Current with { PickedTarget = target };
                    quest.SetFact("pick:" + stepName, target);
                    _pendingEvents.Add(DaggerfallWorldsQuestEvents.FactChanged);
                    break;
                }
                case DaggerfallQuestTaskOperationKind.StartQuest:
                    ScheduleStart(ResolveSource(op.Targets.Single()), null, instance.FactionId,
                        $"{instance.InstanceId}:start:{stepName}:{actionIndex}", instance.QuestorId);
                    break;
                case DaggerfallQuestTaskOperationKind.RunQuest:
                {
                    string? branch = RunChild(instance, stepName, op, actionIndex, holder);
                    if (branch is null) done = false;
                    else
                    {
                        quest.SetFact("run:" + stepName, branch);
                        _pendingEvents.Add(DaggerfallWorldsQuestEvents.FactChanged);
                    }
                    break;
                }
                case DaggerfallQuestTaskOperationKind.GetItem:
                    _ = Items.Get(instance, op.Targets[0]);
                    _pendingEvents.Add(DaggerfallWorldsQuestEvents.InventoryChanged);
                    break;
                case DaggerfallQuestTaskOperationKind.TakeItem:
                    _ = Items.Take(instance, op.Targets[0]);
                    _pendingEvents.Add(DaggerfallWorldsQuestEvents.InventoryChanged);
                    break;
                case DaggerfallQuestTaskOperationKind.MakePermanent:
                    _ = Items.MakePermanent(instance, op.Targets[0]);
                    break;
                case DaggerfallQuestTaskOperationKind.GiveItem:
                    done = GiveItem(instance, op, holder, actionIndex);
                    break;
                case DaggerfallQuestTaskOperationKind.GivePc:
                    done = GivePc(instance, op, holder, actionIndex, _activeCalendar, _activeElapsedSeconds);
                    break;
                case DaggerfallQuestTaskOperationKind.PayMoney:
                {
                    string? branch = holder.Current.PaymentBranch ?? PayMoney(op);
                    if (branch is not null)
                    {
                        holder.OperationState[0] = holder.Current with { PaymentBranch = branch };
                        quest.SetFact("pay:" + stepName, branch);
                        _pendingEvents.Add(DaggerfallWorldsQuestEvents.FactChanged);
                    }
                    break;
                }
                case DaggerfallQuestTaskOperationKind.ReservePlace:
                case DaggerfallQuestTaskOperationKind.PlaceFoe:
                case DaggerfallQuestTaskOperationKind.PlaceItem:
                case DaggerfallQuestTaskOperationKind.PlaceNpc:
                    PlaceResource(instance, op, stepName, actionIndex);
                    break;
                case DaggerfallQuestTaskOperationKind.CreateNpc:
                case DaggerfallQuestTaskOperationKind.HideNpc:
                case DaggerfallQuestTaskOperationKind.RestoreNpc:
                case DaggerfallQuestTaskOperationKind.DestroyNpc:
                    NpcCommand(instance, op, stepName, actionIndex);
                    break;
                case DaggerfallQuestTaskOperationKind.AddQuestor:
                case DaggerfallQuestTaskOperationKind.DropQuestor:
                case DaggerfallQuestTaskOperationKind.AddFace:
                case DaggerfallQuestTaskOperationKind.DropFace:
                case DaggerfallQuestTaskOperationKind.MuteNpc:
                    NpcOverlay(instance, op);
                    break;
                case DaggerfallQuestTaskOperationKind.KillFoe:
                case DaggerfallQuestTaskOperationKind.RemoveFoe:
                case DaggerfallQuestTaskOperationKind.DismissFoe:
                    FoeCommand(instance, op);
                    break;
                case DaggerfallQuestTaskOperationKind.FoeTeam:
                case DaggerfallQuestTaskOperationKind.FoeInfighting:
                case DaggerfallQuestTaskOperationKind.FoeRestraint:
                case DaggerfallQuestTaskOperationKind.Enemies:
                    done = FoeRelation(instance, op);
                    break;
                case DaggerfallQuestTaskOperationKind.CreateFoe:
                    SpawnFoes(instance, op, holder, actionIndex, _activeCalendar);
                    done = op.FoeSpawn?.MaximumGroups is { } max && (holder.Current.FoeSpawn?.CompletedGroups ?? 0) >= max;
                    break;
                case DaggerfallQuestTaskOperationKind.SpawnCityGuards:
                    done = SpawnGuards(instance, op, holder, actionIndex, _activeElapsedSeconds);
                    break;
                case DaggerfallQuestTaskOperationKind.AddDialog:
                case DaggerfallQuestTaskOperationKind.DialogLink:
                    DialogueLink(instance, op);
                    break;
                case DaggerfallQuestTaskOperationKind.RevealPlace:
                case DaggerfallQuestTaskOperationKind.TeleportPlace:
                case DaggerfallQuestTaskOperationKind.WorldUpdate:
                    done = WorldAction(instance, op);
                    break;
                case DaggerfallQuestTaskOperationKind.ChangeRepute:
                case DaggerfallQuestTaskOperationKind.LegalRepute:
                case DaggerfallQuestTaskOperationKind.SetCrime:
                case DaggerfallQuestTaskOperationKind.DeposeOffice:
                case DaggerfallQuestTaskOperationKind.DeclareRegency:
                case DaggerfallQuestTaskOperationKind.RestoreOffice:
                    _ = SocialAction(instance, op);
                    _pendingEvents.Add(DaggerfallWorldsQuestEvents.ReputeChanged);
                    break;
                case DaggerfallQuestTaskOperationKind.MakePcDiseased:
                case DaggerfallQuestTaskOperationKind.CurePcDisease:
                    DiseaseAction(instance, op);
                    break;
                case DaggerfallQuestTaskOperationKind.CureVampirism:
                    _ = CureVampirism();
                    break;
                case DaggerfallQuestTaskOperationKind.CureLycanthropy:
                    _ = CureLycanthropy();
                    break;
                case DaggerfallQuestTaskOperationKind.CastSpellOnFoe:
                    done = MagicAction(instance, op, holder);
                    break;
                case DaggerfallQuestTaskOperationKind.PlaySound:
                case DaggerfallQuestTaskOperationKind.PlaySong:
                case DaggerfallQuestTaskOperationKind.PlayVideo:
                    done = MediaAction(instance, op, holder, _activeCalendar);
                    break;
                case DaggerfallQuestTaskOperationKind.TrainPc:
                    Runtime.Train(instance, op);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported quest action kind '{op.Kind}'.");
            }
        }
        catch (NotSupportedException error)
        {
            holder.OperationState[0] = holder.Current with { UnavailableReason = error.Message };
            done = true;
        }
        if (holder.Current != instance.GetReceipt(key)) instance.SetReceipt(key, holder.Current);
        return done;
    }

    private void TickOngoingActions(DaggerfallQuestRuntimeInstance instance)
    {
        if (instance.OngoingActions.Count == 0 || WorldsQuest(instance) is not { IsOpen: true } wq) return;
        DaggerfallWorldsQuestDocument doc = Document(instance.SourceFile);
        foreach (string ongoingKey in instance.OngoingActions.ToArray())
        {
            string[] parts = ongoingKey.Split(':');
            if (parts.Length != 3 || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int actionIndex))
            {
                instance.OngoingActions.Remove(ongoingKey);
                continue;
            }
            string scope = parts[0];
            string stepName = parts[1];
            IReadOnlyList<WorldsQuestActionSpec>? list = scope == "limit"
                ? doc.Limits.FirstOrDefault(l => l.Name == stepName)?.Actions
                : doc.Waits.FirstOrDefault(w => w.Name == stepName)?.Actions;
            if (list is null || actionIndex < 0 || actionIndex >= list.Count)
            {
                instance.OngoingActions.Remove(ongoingKey);
                continue;
            }
            if (RunSingleAction(wq, instance, stepName, scope, actionIndex, list[actionIndex]))
                instance.OngoingActions.Remove(ongoingKey);
        }
    }

    private static void StopOngoingForSteps(DaggerfallQuestRuntimeInstance instance, IReadOnlyList<string> closedSteps)
    {
        if (instance.OngoingActions.Count == 0) return;
        instance.OngoingActions.RemoveAll(key =>
        {
            string[] parts = key.Split(':');
            return parts.Length == 3 && closedSteps.Contains(parts[1], StringComparer.Ordinal);
        });
    }

    private static (string Scope, int Index) LocateAction(DaggerfallWorldsQuestDocument doc, string stepName, WorldsQuestActionSpec action)
    {
        WorldsQuestWaitSpec? wait = doc.Waits.FirstOrDefault(w => w.Name == stepName);
        if (wait?.Actions is { } wa)
        {
            for (int i = 0; i < wa.Count; i++)
                if (ReferenceEquals(wa[i], action)) return ("wait", i);
        }
        WorldsQuestLimitSpec? limit = doc.Limits.FirstOrDefault(l => l.Name == stepName);
        if (limit?.Actions is { } la)
        {
            for (int i = 0; i < la.Count; i++)
                if (ReferenceEquals(la[i], action)) return ("limit", i);
        }
        return ("wait", 0);
    }

    private static bool IsWithinDailyWindow(DaggerfallCalendar calendar, int minMinute, int maxMinute)
    {
        int minuteOfDay = (calendar.Hour * 60) + calendar.Minute;
        return minMinute <= maxMinute
            ? minuteOfDay >= minMinute && minuteOfDay <= maxMinute
            : minuteOfDay >= minMinute || minuteOfDay <= maxMinute;
    }

    private static DaggerfallQuestPromptOption[] PromptChoices(DaggerfallQuestTaskOperation operation) =>
        operation.PromptOptions ?? [new(3, "Yes", operation.Targets[0]), new(4, "No", operation.Targets[1])];

    private string PickOneTarget(DaggerfallQuestRuntimeInstance instance, string stepName, int actionIndex, string[] targets)
    {
        int selected = checked((int)_random.DrawKeyed(new KeyedRngRequest(0, "daggerfall.quest.pick-one-of", $"{instance.InstanceId}:{stepName}:{actionIndex}", 0, targets.Length - 1)).Value);
        return targets[selected];
    }

    private string? RunChild(DaggerfallQuestRuntimeInstance instance, string stepName,
        DaggerfallQuestTaskOperation operation, int operationIndex, DaggerfallQuestReceiptHolder holder)
    {
        DaggerfallQuestTaskOperationState receipt = holder.Current;
        string childId = receipt.ChildInstanceId ?? $"{instance.InstanceId}:run:{stepName}:{operationIndex}";
        if (receipt.ChildInstanceId is null)
        {
            if (!TryResolveSource(operation.Targets[0], out string? source)) return operation.Targets[2];
            if (WouldCreateCycle(instance.InstanceId, source!))
                throw new ArgumentException($"Quest child action at line {operation.SourceLine} rejects a child cycle through '{source}'.");
            ScheduleStart(source!, instance.InstanceId, instance.FactionId, childId, instance.QuestorId);
            holder.OperationState[0] = receipt with { ChildInstanceId = childId };
            return null;
        }
        if (_pendingStarts.ContainsKey(childId)) return null;
        if (!_instances.TryGetValue(childId, out DaggerfallQuestRuntimeInstance? child)) return operation.Targets[2];
        if (child.Lifecycle is DaggerfallQuestLifecycle.Active) return null;
        return child.Succeeded == true ? operation.Targets[1] : operation.Targets[2];
    }

    // ── State mutations, persistence & cleanup ───────────────────────────────

    internal DaggerfallQuestInstanceSave SetResource(string instanceId, DaggerfallQuestResourceState resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        DaggerfallQuestRuntimeInstance instance = Active(instanceId);
        string symbol = DaggerfallQuestInstanceSave.Canonical(resource.Symbol, $"quest instance '{instanceId}' resource");
        instance.Resources = instance.Resources.Where(value => DaggerfallQuestInstanceSave.Canonical(value.Symbol, $"quest instance '{instanceId}' resource") != symbol).Append(resource).ToArray();
        ValidateRuntime(instance);
        return instance.Capture();
    }

    internal DaggerfallQuestInstanceSave SetSymbol(string instanceId, DaggerfallQuestSymbolState symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        DaggerfallQuestRuntimeInstance instance = Active(instanceId);
        string name = DaggerfallQuestInstanceSave.Canonical(symbol.Symbol, $"quest instance '{instanceId}' symbol");
        instance.Symbols = instance.Symbols.Where(value => DaggerfallQuestInstanceSave.Canonical(value.Symbol, $"quest instance '{instanceId}' symbol") != name).Append(symbol).ToArray();
        ValidateRuntime(instance);
        return instance.Capture();
    }

    internal bool TryGet(string instanceId, out DaggerfallQuestInstanceSave? instance)
    {
        if (_instances.TryGetValue(instanceId, out DaggerfallQuestRuntimeInstance? value)) { instance = value.Capture(); return true; }
        instance = null;
        return false;
    }

    internal DaggerfallQuestInstancesSave Capture() => new([.. _instances.Values.OrderBy(value => value.InstanceId, StringComparer.Ordinal).Select(instance => instance.Capture())])
    {
        WorldsState = _worldsQuests.Read(),
        PlaySeconds = _playSeconds,
        Messages = Messages.Capture(),
        Finished = [.. _finished],
        OfferSequence = _offerSequence, PendingOffer = PendingOffer,
        WorkPool = _workPool with { Contacts = [.. _workPool.Contacts] },
        AcceptedOneTimeSources = [.. _acceptedOneTimeSources.Order(StringComparer.Ordinal)],
        PendingStarts = [.. _pendingStarts.Values.OrderBy(value => value.InstanceId, StringComparer.Ordinal)],
    };

    internal void Restore(DaggerfallQuestInstancesSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        foreach (DaggerfallQuestInstanceSave instance in saved.Instances)
            _admission?.RequireRunnable(instance.SourceFile);
        foreach (DaggerfallQuestStartSave start in saved.PendingStarts)
            _admission?.RequireRunnable(start.SourceFile);
        saved.Validate(_definitions);
        if (saved.PendingOffer is { } offer) _admission?.RequireRunnable(offer.Quest.SourceFile);
        PendingOffer = saved.PendingOffer;
        _offerSequence = saved.OfferSequence;
        _playSeconds = saved.PlaySeconds;
        _workPool = saved.WorkPool with { Contacts = [.. saved.WorkPool.Contacts] };
        _acceptedOneTimeSources.Clear();
        _acceptedOneTimeSources.UnionWith(saved.AcceptedOneTimeSources);

        _worldsQuests = new Quests(_worldsKinds, warn: message => System.Diagnostics.Trace.TraceWarning("RustyWorlds.Questing: " + message));
        if (saved.WorldsState is { } worldsState)
            _worldsQuests.Restore(worldsState);

        Dictionary<string, DaggerfallQuestRuntimeInstance> restored = new(StringComparer.Ordinal);
        Dictionary<string, DaggerfallQuestRuntimeInstance> byWorldsName = new(StringComparer.Ordinal);
        foreach (DaggerfallQuestInstanceSave instance in saved.Instances)
        {
            DaggerfallQuestRuntimeInstance runtime = new(instance);
            restored.Add(instance.InstanceId, runtime);
            if (runtime.WorldsQuestName is string wname)
            {
                if (!byWorldsName.TryAdd(wname, runtime))
                    throw new ArgumentException($"Saved quest '{instance.InstanceId}' duplicates Rusty Worlds quest name '{wname}'.");
                if (runtime.Lifecycle == DaggerfallQuestLifecycle.Active && _worldsQuests.Of(wname) is null)
                    throw new ArgumentException($"Saved active quest '{instance.InstanceId}' refers to missing Rusty Worlds quest '{wname}'.");
            }
        }
        _instances.Clear();
        foreach ((string id, DaggerfallQuestRuntimeInstance instance) in restored) _instances.Add(id, instance);
        _instancesByWorldsName.Clear();
        foreach ((string wname, DaggerfallQuestRuntimeInstance instance) in byWorldsName) _instancesByWorldsName.Add(wname, instance);
        _pendingStarts.Clear();
        foreach (DaggerfallQuestStartSave start in saved.PendingStarts) _pendingStarts.Add(start.InstanceId, start);

        ValidateRelationships();
        foreach (DaggerfallQuestRuntimeInstance instance in _instances.Values)
            ValidateOperationReceipts(instance, Document(instance.SourceFile));
        foreach (DaggerfallQuestChoiceSave choice in saved.Messages.Choices)
        {
            DaggerfallQuestRuntimeInstance instance = _instances.TryGetValue(choice.InstanceId, out DaggerfallQuestRuntimeInstance? runtime)
                ? runtime : throw new ArgumentException($"Saved quest choice refers to missing instance '{choice.InstanceId}'.");
            ValidatePromptChoice(instance, Document(instance.SourceFile), choice);
        }
        if (saved.Messages.Pending is { } pending)
        {
            DaggerfallQuestRuntimeInstance instance = _instances.TryGetValue(pending.InstanceId, out DaggerfallQuestRuntimeInstance? runtime)
                ? runtime : throw new ArgumentException($"Saved quest prompt refers to missing instance '{pending.InstanceId}'.");
            ValidatePendingPrompt(instance, Document(instance.SourceFile), pending);
        }
        Messages.Restore(saved.Messages, _instances);
        RestoreFinished(saved.Finished);
        foreach (var instance in _instances.Values)
            foreach (var reward in instance.Receipts.Values.Select(operation => operation.Reward).OfType<DaggerfallQuestRewardState>())
                if (!reward.LootOpened && reward.GroundContainer is not null && !Messages.Deliveries.Any(delivery =>
                    delivery.InstanceId == instance.InstanceId && delivery.Id == reward.DeliveryId && delivery.MessageId == 1004
                    && delivery.Delivery == DaggerfallQuestMessageDelivery.Popup))
                    throw new ArgumentException("Pending quest reward loot requires its completion notification.");
    }

    private DaggerfallQuestInstanceSave Transition(string instanceId, DaggerfallQuestLifecycle lifecycle, string outcome)
    {
        if (string.IsNullOrWhiteSpace(outcome)) throw new ArgumentException("A completed or failed quest needs an outcome.", nameof(outcome));
        DaggerfallQuestRuntimeInstance instance = Active(instanceId);
        instance.Lifecycle = lifecycle;
        instance.Outcome = outcome;
        instance.Succeeded = lifecycle == DaggerfallQuestLifecycle.Completed;
        instance.TerminalMessageId = null;
        instance.OngoingActions.Clear();
        if (WorldsQuest(instance) is { IsOpen: true } wq)
            EndWorldsQuest(wq, outcome);
        SettleFaction(instance);
        ClearWorldLinks(instance);
        ValidateRuntime(instance);
        return instance.Capture();
    }

    private void ClearWorldLinks(DaggerfallQuestRuntimeInstance instance)
    {
        DropPlacements(instance, _ => true);
        Messages.RemoveDialogue(instance.InstanceId);
        long[] droppedEscorts = instance.Resources
            .Where(resource => resource.EscortFaceMedia is not null)
            .SelectMany(resource => resource.Binding.ActorIds)
            .Distinct()
            .ToArray();
        instance.Resources = instance.Resources.Select(resource => resource with { DialogueVisible = false, DialogueLinks = [], IsQuestor = false, IsMuted = false, EscortFaceMedia = null, EscortFaceOrder = 0 }).ToArray();
        foreach (long actorId in droppedEscorts) _escortFaceChanged?.Invoke(actorId, null, 0);
        _removeCarriedQuestItems?.Invoke(instance.InstanceId);
    }

    private void DropPlacements(DaggerfallQuestRuntimeInstance instance, Func<DaggerfallQuestPlacementOperation, bool> dropped)
    {
        long[] placed = [.. PlacedPeople(instance, instance.Placements.Where(dropped))];
        instance.Placements = [.. instance.Placements.Where(placement => !dropped(placement))];
        HashSet<long> stillPlaced = [.. _instances.Values.Where(other => other.Lifecycle == DaggerfallQuestLifecycle.Active || other == instance)
            .SelectMany(other => PlacedPeople(other, other.Placements))];
        long[] released = [.. placed.Distinct().Where(id => !stillPlaced.Contains(id))];
        if (released.Length > 0) _returnPlacedPeople?.Invoke(released);
    }

    private static IEnumerable<long> PlacedPeople(DaggerfallQuestRuntimeInstance instance, IEnumerable<DaggerfallQuestPlacementOperation> placements) => placements
        .Where(placement => placement.Applied is not null)
        .SelectMany(placement => instance.Resources.Where(resource => resource.Symbol == placement.ResourceSymbol))
        .SelectMany(resource => resource.Binding.ActorIds);

    private DaggerfallQuestRuntimeInstance Active(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || !_instances.TryGetValue(instanceId, out DaggerfallQuestRuntimeInstance? instance)) throw new KeyNotFoundException($"Quest instance '{instanceId}' does not exist.");
        if (instance.Lifecycle != DaggerfallQuestLifecycle.Active) throw new InvalidOperationException($"Quest instance '{instanceId}' is already {instance.Lifecycle}.");
        return instance;
    }

    private void ValidateRuntime(DaggerfallQuestRuntimeInstance instance)
    {
        DaggerfallQuestInstanceSave captured = instance.Capture();
        captured.Validate(_definitions);
    }

    internal void ScheduleChild(string parentInstanceId, string sourceReference, int factionId, string childInstanceId)
    {
        if (!_instances.TryGetValue(parentInstanceId, out DaggerfallQuestRuntimeInstance? parent))
            throw new KeyNotFoundException($"Quest parent '{parentInstanceId}' does not exist.");
        string source = ResolveSource(sourceReference);
        if (WouldCreateCycle(parent.InstanceId, source))
            throw new ArgumentException($"Daggerfall policy rejects a child cycle through '{source}'.");
        ScheduleStart(source, parent.InstanceId, factionId, childInstanceId, parent.QuestorId);
    }

    private DaggerfallQuestItems Items => _items ?? throw new InvalidOperationException("Quest items require the session inventory owner.");
    private DaggerfallQuestRuntime Runtime => _runtime ?? throw new InvalidOperationException("Daggerfall quest runtime has not been bound to this session.");

    private void ScheduleStart(string sourceFile, string? parentInstanceId, int factionId, string instanceId, long? questorId)
    {
        if (factionId < 0 || factionId != 0 && !_definitions.Factions.Factions.ContainsKey(factionId))
            throw new ArgumentOutOfRangeException(nameof(factionId), $"Unknown quest faction {factionId}.");
        if (_instances.ContainsKey(instanceId) || _pendingStarts.ContainsKey(instanceId)) return;
        _pendingStarts.Add(instanceId, new(instanceId, sourceFile, parentInstanceId, factionId) { QuestorId = questorId });
    }

    private void AdmitPendingStarts()
    {
        DaggerfallQuestStartSave[] pending = [.. _pendingStarts.Values.OrderBy(value => value.InstanceId, StringComparer.Ordinal)];
        foreach (DaggerfallQuestStartSave start in pending)
        {
            DaggerfallQuestSourceDefinition source = _definitions.QuestSources.Resolve(start.SourceFile);
            StartCore(new(start.InstanceId, source.SourceFile, source.Name, DaggerfallQuestLifecycle.Active, null, [], [])
            {
                ParentInstanceId = start.ParentInstanceId,
                FactionId = start.FactionId,
                QuestorId = start.QuestorId,
            });
            _pendingStarts.Remove(start.InstanceId);
        }
    }

    private void TombstoneAndCleanup(long now)
    {
        foreach (DaggerfallQuestRuntimeInstance instance in _instances.Values)
            if (instance.Lifecycle is DaggerfallQuestLifecycle.Completed or DaggerfallQuestLifecycle.Failed or DaggerfallQuestLifecycle.Ended)
            {
                SettleFaction(instance);
                if (Messages.RetainJournal(instance, _textContext)) RecordFinished(instance, now);
                instance.TerminalMessageId = null;
                instance.OngoingActions.Clear();
                if (WorldsQuest(instance) is { IsOpen: true } wq)
                    EndWorldsQuest(wq, instance.Outcome ?? "ended");
                ClearWorldLinks(instance);
                TerminateChildren(instance);
                instance.Lifecycle = DaggerfallQuestLifecycle.Tombstoned;
                instance.TombstoneAtSeconds = now;
            }
        string[] expired = [.. _instances.Values
            .Where(instance => instance.Lifecycle == DaggerfallQuestLifecycle.Tombstoned && !DaggerfallQuestSourceDefinition.IsProtectedMainQuest(instance.SourceFile)
                && now - instance.TombstoneAtSeconds!.Value > TombstoneRetentionSeconds)
            .Select(instance => instance.InstanceId)];
        foreach (string id in expired)
        {
            if (_instances.TryGetValue(id, out var removed) && removed.WorldsQuestName is string wname)
                _instancesByWorldsName.Remove(wname);
            _instances.Remove(id);
        }
        if (expired.Length > 0) Messages.RemoveInstances(new HashSet<string>(expired, StringComparer.Ordinal));
    }

    private string ResolveSource(string reference)
    {
        if (TryResolveSource(reference, out string? source)) return source!;
        throw new ArgumentException($"Quest source '{reference}' is not admitted.");
    }

    private bool TryResolveSource(string reference, out string? source)
    {
        string requested = reference.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? reference : reference + ".txt";
        if (_definitions.QuestSources.Quests.TryGetValue(requested, out DaggerfallQuestSourceDefinition? direct))
        {
            source = RequireActiveOffer(direct).SourceFile;
            return true;
        }
        DaggerfallQuestSourceDefinition? named = _definitions.QuestSources.Quests.Values.SingleOrDefault(s => s.Name.Equals(reference, StringComparison.OrdinalIgnoreCase));
        if (named is null)
        {
            source = null;
            return false;
        }
        source = RequireActiveOffer(named).SourceFile;
        return true;
    }

    private DaggerfallQuestSourceDefinition RequireActiveOffer(DaggerfallQuestSourceDefinition source)
    {
        DaggerfallQuestCatalogRow? catalog = _definitions.QuestSources.Catalog.Rows.SingleOrDefault(row => row.Name.Equals(source.Name, StringComparison.OrdinalIgnoreCase));
        if (catalog is not null && !catalog.Active) throw new ArgumentException($"Quest source '{source.Name}' is not an active Daggerfall catalog offer.");
        return source;
    }

    private bool WouldCreateCycle(string parentInstanceId, string childSource)
    {
        for (DaggerfallQuestRuntimeInstance? cursor = _instances[parentInstanceId]; cursor is not null;)
        {
            if (cursor.SourceFile.Equals(childSource, StringComparison.Ordinal)) return true;
            cursor = cursor.ParentInstanceId is not null && _instances.TryGetValue(cursor.ParentInstanceId, out DaggerfallQuestRuntimeInstance? parent) ? parent : null;
        }
        return false;
    }

    private void TerminateChildren(DaggerfallQuestRuntimeInstance parent)
    {
        foreach (DaggerfallQuestRuntimeInstance child in _instances.Values.Where(child => child.ParentInstanceId == parent.InstanceId && child.Lifecycle == DaggerfallQuestLifecycle.Active))
        {
            child.Lifecycle = DaggerfallQuestLifecycle.Failed;
            child.Outcome = $"Parent quest '{parent.InstanceId}' ended.";
            child.Succeeded = false;
            child.TerminalMessageId = null;
            child.OngoingActions.Clear();
            if (WorldsQuest(child) is { IsOpen: true } wq) EndWorldsQuest(wq, child.Outcome);
            ClearWorldLinks(child);
        }
        foreach (string id in _pendingStarts.Values.Where(start => start.ParentInstanceId == parent.InstanceId).Select(start => start.InstanceId).ToArray())
            _pendingStarts.Remove(id);
    }

    private void ValidateRelationships()
    {
        foreach (DaggerfallQuestRuntimeInstance instance in _instances.Values)
        {
            if (instance.ParentInstanceId is null) continue;
            if (!_instances.ContainsKey(instance.ParentInstanceId))
                throw new ArgumentException($"Quest instance '{instance.InstanceId}' refers to missing parent '{instance.ParentInstanceId}'.");
            HashSet<string> ancestry = [instance.InstanceId];
            for (DaggerfallQuestRuntimeInstance current = instance; current.ParentInstanceId is { } parent; current = _instances[parent])
                if (!ancestry.Add(parent)) throw new ArgumentException($"Quest instance '{instance.InstanceId}' has a cyclic parent relationship.");
        }
        foreach (DaggerfallQuestStartSave start in _pendingStarts.Values)
            if (start.ParentInstanceId is not null && !_instances.ContainsKey(start.ParentInstanceId))
                throw new ArgumentException($"Pending quest start '{start.InstanceId}' refers to missing parent '{start.ParentInstanceId}'.");
    }

    private void ValidatePendingPrompt(DaggerfallQuestRuntimeInstance instance, DaggerfallWorldsQuestDocument doc, DaggerfallQuestPromptSave prompt)
    {
        DaggerfallQuestTaskOperation op = ResolvePromptOperation(doc, prompt.TaskSymbol, prompt.OperationIndex);
        int expected = Messages.ResolvePromptMessage(instance, op);
        if (prompt.MessageId != expected)
            throw new ArgumentException($"Saved quest prompt message {prompt.MessageId} does not match source prompt {expected}.");
        DaggerfallQuestPromptOption[] expectedOptions = PromptChoices(op);
        if (!prompt.Options.SequenceEqual(expectedOptions))
            throw new ArgumentException("Saved quest prompt choices do not match its source prompt.");
    }

    private void ValidatePromptChoice(DaggerfallQuestRuntimeInstance instance, DaggerfallWorldsQuestDocument doc, DaggerfallQuestChoiceSave choice)
    {
        DaggerfallQuestTaskOperation op = ResolvePromptOperation(doc, choice.TaskSymbol, choice.OperationIndex);
        int expected = Messages.ResolvePromptMessage(instance, op);
        if (choice.MessageId != expected)
            throw new ArgumentException($"Saved quest choice message {choice.MessageId} does not match source prompt {expected}.");
        if (!PromptChoices(op).Any(o => o.Id == choice.ChoiceId && o.Target == choice.Target))
            throw new ArgumentException("Saved quest choice does not match its source prompt options.");
    }

    private void ValidatePromptAndChoice(DaggerfallQuestRuntimeInstance instance, DaggerfallWorldsQuestDocument doc, DaggerfallQuestPromptSave prompt, DaggerfallQuestChoiceSave choice)
    {
        ValidatePendingPrompt(instance, doc, prompt);
        if (!prompt.Options.Any(option => option.Id == choice.ChoiceId && option.Target == choice.Target))
            throw new ArgumentException("Quest prompt choice target does not match its pending operation.");
    }

    private static DaggerfallQuestTaskOperation ResolvePromptOperation(DaggerfallWorldsQuestDocument doc, string stepName, int operationIndex)
    {
        WorldsQuestWaitSpec? wait = doc.Waits.FirstOrDefault(w => w.Name == stepName);
        if (wait?.Actions is { } actions && operationIndex >= 0 && operationIndex < actions.Count && actions[operationIndex].Kind == "prompt")
            return DaggerfallWorldsQuestOps.FromAction(actions[operationIndex], operationIndex);
        throw new ArgumentException($"Quest '{doc.Name}' has no prompt action at '{stepName}' index {operationIndex}.");
    }

    private void ValidateOperationReceipts(DaggerfallQuestRuntimeInstance instance, DaggerfallWorldsQuestDocument doc)
    {
        foreach ((string key, DaggerfallQuestTaskOperationState receipt) in instance.Receipts)
        {
            if (receipt.ObservedCastSequence is <= 0)
                throw new ArgumentException($"Quest receipt '{key}' has invalid observed cast sequence.");
            if (receipt.Sound is { } sound && (sound.Played < 0 || sound.LastPlayedSecond < 0))
                throw new ArgumentException($"Quest receipt '{key}' has invalid sound state.");
            if (receipt.ItemTransfer is { } transfer)
            {
                var recipient = instance.Resources.SingleOrDefault(resource => resource.Symbol == transfer.Recipient);
                if (recipient is null || transfer.Recipients is null || transfer.Recipients.Distinct().Count() != transfer.Recipients.Length
                    || transfer.Recipients.Any(id => !recipient.Binding.ActorIds.Contains(id)) || (recipient.SelectedFoe is not null) != (transfer.Prototype is not null))
                    throw new ArgumentException("Quest item transfer requires its selected actor recipient and admitted copies.");
                if (transfer.Prototype is { } prototype)
                {
                    prototype.Metadata.Validate();
                    _definitions.RequireItem(new(prototype.Item.Value));
                    var item = instance.Resources.SingleOrDefault(resource => resource.Symbol == transfer.Item)?.SelectedItem;
                    bool linked = prototype.Metadata.QuestId == instance.InstanceId && prototype.Metadata.QuestItemSymbol == transfer.Item;
                    bool permanent = prototype.Metadata.QuestId is null && prototype.Metadata.QuestItemSymbol is null && item?.Metadata.QuestId is null;
                    if (prototype.Quantity == 0 || item is null || prototype.Item != item.Item || !linked && !permanent)
                        throw new ArgumentException("Queued quest foe item has invalid content or provenance.");
                }
            }
            if (receipt.Reward is { } reward && (!double.IsFinite(reward.DelaySeconds) || reward.DelaySeconds < 0 || reward.GroundContainer <= 0 || reward.DeliveryId == 0
                || reward.DeliveryId is not null && reward.GroundContainer is null && !reward.LootOpened))
                throw new ArgumentException("Quest reward state has an invalid delay or pending loot notification.");
            if (receipt.GuardSpawn is { } guardSpawn)
            {
                guardSpawn.Validate();
                if (!_definitions.Locations.Records.Any(value => value.Id == guardSpawn.Location)
                    || _placementNpcs is not null && guardSpawn.CandidateNpcs.Any(id => !_placementNpcs.All.Any(npc => npc.DurableId == id)))
                    throw new ArgumentException("Quest guard request names an unavailable location or NPC candidate.");
            }
            if (receipt.FoeSpawn is { } spawn)
            {
                if (spawn.Attempts < 0
                    || spawn.LastAttemptSeconds is null && (spawn.Attempts != 0 || spawn.CompletedGroups != 0 || spawn.PendingRemaining != 0)
                    || spawn.CompletedGroups < 0 || spawn.PendingRemaining < 0 || (spawn.PendingRemaining == 0) != (spawn.PendingProfile is null))
                    throw new ArgumentException("Quest foe spawn schedule does not match its source or pending group.");
                spawn.PendingProfile?.Validate();
            }
            if (receipt.NpcAvailability is { } availability && (availability.ActorId <= 0 || _placementNpcs is not null && !_placementNpcs.IsStatic(availability.ActorId)))
                throw new ArgumentException("Quest NPC availability requires its actual static NPC interaction.");
            receipt.Location?.Validate();
        }
    }
}
