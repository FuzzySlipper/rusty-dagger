using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;
using RustyWorlds.Walking;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using EngineEquipmentSlotId = Rusty.Engine.Mechanics.EquipmentSlotId;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Owns Daggerfall's live <see cref="Search"/> and <see cref="PackPage"/> backing (Wave 4e, #13454):
/// binds the player's live carried pack, equipment slots (<see cref="Gear"/>), Daggerfall item verbs
/// (Equip, Unequip, Use, Info, Drop), and any open corpse/ground container directly over the session's
/// <see cref="DaggerfallContainers"/> and canonical inventory/loot owners.
/// </summary>
internal sealed class DaggerfallWorldsPackHost
{
    private static readonly Verb EquipVerb = new("equip", "Equips an item from your pack.") { Portions = true, OneAtATime = true };
    private static readonly Verb UnequipVerb = new("unequip", "Unequips a worn item into your pack.") { Portions = true, OneAtATime = true };
    private static readonly Verb UseVerb = new("use", "Uses a carried item (potion, book, light, or magic item).") { Portions = true, OneAtATime = true };
    private static readonly Verb InfoVerb = new("info", "Inspects a carried item.") { Portions = true, OneAtATime = true };
    private static readonly Verb DropVerb = new("drop", "Drops a carried item onto the ground.") { Portions = true };
    private static readonly Use SearchContainerUse = new(new Verb("search", "Searches a container."), "Search");

    private readonly DaggerfallContainers _containers;
    private readonly MechanicsInventoryCoordinator _inventory;
    private readonly DaggerfallDefinitions _definitions;
    private readonly DaggerfallItemInstances _instances;
    private readonly DaggerfallEncumbrancePolicy _encumbrance;
    private readonly ISpatialService _spatial;
    private readonly Func<SpatialSession> _spatialSession;
    private readonly DaggerfallInventoryPresentation? _inventoryUi;
    private readonly DaggerfallLootPresentation? _lootUi;
    private readonly DaggerfallLootActions? _lootActions;
    private readonly DaggerfallCurrencyService? _currency;
    private readonly Func<bool>? _suppressInventory;

    private readonly PackPage _packPage;

    private Search? _search;
    private SpatialSession? _session;
    private Roster? _roster;
    private Contents? _contents;
    private People? _people;
    private ActorId _playerId;
    private ActorId? _openActorId;
    private string? _openToken;
    private string? _openTitle;
    private string _said = "";
    private string? _lastActionSaid;
    private bool _syncingContainer;

    internal DaggerfallWorldsPackHost(
        DaggerfallContainers containers,
        MechanicsInventoryCoordinator inventory,
        DaggerfallDefinitions definitions,
        DaggerfallItemInstances instances,
        DaggerfallEncumbrancePolicy encumbrance,
        ISpatialService spatial,
        Func<SpatialSession> spatialSession,
        DaggerfallInventoryPresentation? inventoryUi = null,
        DaggerfallLootPresentation? lootUi = null,
        DaggerfallLootActions? lootActions = null,
        DaggerfallCurrencyService? currency = null,
        Func<bool>? suppressInventory = null)
    {
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _encumbrance = encumbrance ?? throw new ArgumentNullException(nameof(encumbrance));
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        _spatialSession = spatialSession ?? throw new ArgumentNullException(nameof(spatialSession));
        _inventoryUi = inventoryUi;
        _lootUi = lootUi;
        _lootActions = lootActions;
        _currency = currency;
        _suppressInventory = suppressInventory;
        _packPage = new PackPage(new DaggerfallPackWords(this));
    }

    internal Search Search => EnsureSearch();
    internal bool IsOpen => _search is { IsOpen: true };
    internal bool HasOpenLoot => _search is { IsOpen: true, Showing: not null };

    internal Refusal? OpenPack()
    {
        if (_suppressInventory?.Invoke() == true)
            return new Refusal(RefusalKind.AgainstTheRules, DaggerfallRacialOverrideView.InventoryRefusal);
        _said = "";
        return EnsureSearch().ShowPack();
    }

    internal void Close()
    {
        if (_search is { IsOpen: true }) _search.Close();
        DetachOpenActor();
        _lootUi?.CloseCurrent();
        _said = "";
    }

    /// <summary>
    /// Synchronizes Worlds Pack with live loot openings (corpses, chests, dropped piles, quest rewards)
    /// and racial-form inventory suppression.
    /// </summary>
    internal void SyncLifecycle()
    {
        if (_suppressInventory?.Invoke() == true)
        {
            if (_search is { IsOpen: true }) _search.Close();
            DetachOpenActor();
            return;
        }
        if (_lootUi is null) return;
        string? liveToken = _lootUi.OpenContainerToken;
        EntityId? liveOwner = _lootUi.OpenContainerOwner;
        if (liveToken is not null && liveOwner is EntityId owner)
        {
            if (!string.Equals(_openToken, liveToken, StringComparison.Ordinal) || _search is not { IsOpen: true })
                OpenContainer(liveToken, owner, _lootUi.OpenContainerTitle ?? "Loot", _lootUi.Message);
            else
                _openTitle = _lootUi.OpenContainerTitle ?? _openTitle;
        }
        else if (_openToken is not null)
        {
            // Loot closed externally (site change, actor retired, or loot-close action).
            DetachOpenActor();
            if (_search is { IsOpen: true, Showing: not null })
                _search.Close();
        }
    }

    internal uint Write(UiValueBuilder values)
    {
        SyncLifecycle();
        if (_search is { IsOpen: true } search)
        {
            Refusal? changed = search.Update();
            if (changed is not null) _said = changed.Why;
        }
        string keys = _search is { IsOpen: true, Showing: not null }
            ? "Click or drag: take · Esc: exit loot"
            : "Click: select · Drag: arrange or equip · Esc: close";
        return _packPage.Write(values, _search, _said, keys);
    }

    internal bool TryHandle(in ProductInputEvent input)
    {
        if (!PackPage.Intent.Matches(input))
            return false;
        if (_suppressInventory?.Invoke() == true)
        {
            _said = DaggerfallRacialOverrideView.InventoryRefusal;
            if (_search is { IsOpen: true }) _search.Close();
            return true;
        }
        Search search = EnsureSearch();
        bool wasShowing = search.Showing is not null;
        _lastActionSaid = null;
        if (_packPage.Do(search, input, out Refusal? refusal))
        {
            if (!search.IsOpen)
            {
                if (wasShowing && _openToken is not null)
                {
                    DetachOpenActor();
                    _lootUi?.CloseCurrent();
                }
                _said = "";
            }
            else if (refusal is not null)
            {
                _said = refusal.Why;
            }
            else if (_lastActionSaid is not null)
            {
                _said = _lastActionSaid;
            }
        }
        return true;
    }

    private void OpenContainer(string token, EntityId owner, string title, string initialMessage)
    {
        if (_syncingContainer) return;
        _syncingContainer = true;
        try
        {
            Search search = EnsureSearch();
            DetachOpenActor();
            ActorId containerActorId = _roster!.Make(WorldsActorOrigin.Made($"loot:{token}"), new Spot("daggerfall", Vector3.Zero));
            _roster.Step(0);
            if (_roster.TryGet(containerActorId, out Actor? actor))
            {
                HoldsThings holds = new(_contents!, new DaggerfallContainer(owner), containerActorId)
                {
                    TakesIn = false,
                    Look = SearchContainerUse,
                    OpenTo = _ => true,
                    Layout = new PackLayout(columns: 6, least: 12),
                };
                actor.Give(holds);
                _openActorId = containerActorId;
                _openToken = token;
                _openTitle = title;
                _said = initialMessage;
                string usableId = _people!.IdOf(containerActorId);
                search.Told(new Used(_playerId, usableId, SearchContainerUse.Verb, UsedHow.Done));
            }
        }
        finally
        {
            _syncingContainer = false;
        }
    }

    private void DetachOpenActor()
    {
        if (_openActorId is ActorId id && _roster is not null)
            _roster.Remove(id, "closed");
        _openActorId = null;
        _openToken = null;
        _openTitle = null;
    }

    private Search EnsureSearch()
    {
        SpatialSession current = _spatialSession();
        if (_search is not null && ReferenceEquals(_session, current))
            return _search;

        _session = current;
        _openActorId = null;
        _openToken = null;
        _openTitle = null;

        EntityStore store = new();
        store.Register(EngineComponentTypes.Transform);
        PackRosterRules rosterRules = new();
        PackActorMaker maker = new();
        Ledger<object, object> ledger = new(maker);
        _roster = new Roster(store, ledger, rosterRules);
        Things things = new(store, rosterRules, _ => { });
        Barriers barriers = new(_spatial, current);
        _contents = new Contents(things, ledger, _roster, _containers.Inner, new DaggerfallPackContentRules(this))
        {
            Drop = null,
        };
        _playerId = _roster.Make(WorldsActorOrigin.Made("player"), new Spot("daggerfall", Vector3.Zero));
        _roster.Step(0);
        _people = new People(_roster, new BodySize(0.5f, 0.5f), who => who == _playerId ? "player" : $"container-{who.Value}");
        Uses uses = new(ledger, _roster, barriers, new PackUseRules(), _people);

        Wearing wearing = new(_contents, new DaggerfallWearRules(this));
        Gear gear = new(wearing, new DaggerfallGearRules(this));

        if (_roster.TryGet(_playerId, out Actor? playerActor))
        {
            DaggerfallPack packContainer = new(_inventory.Component.Owner, _encumbrance, "daggerfall.pack")
            {
                WearsApart = true,
            };
            HoldsThings pack = new(_contents, packContainer, _playerId)
            {
                Layout = new PackLayout(columns: 6, least: 24),
            };
            playerActor.Give(pack);
            playerActor.Give(new PackUses(_contents, new DaggerfallPackUseRules(this)));
        }

        _search = new Search(uses, _contents, _playerId, HandleAsked)
        {
            Gear = gear,
            Filters =
            [
                new PackFilter("Weapons & armour", lot => CategoryOf(lot) == "weapons-armor"),
                new PackFilter("Magic items", lot => CategoryOf(lot) == "magic-items"),
                new PackFilter("Clothing & misc", lot => CategoryOf(lot) == DaggerfallInventoryPresentation.OtherCategory),
                new PackFilter("Ingredients", lot => CategoryOf(lot) == "ingredients"),
            ],
        };
        return _search;
    }

    private Refusal? HandleAsked(Asked asked)
    {
        Search search = _search!;
        string verb = asked.Do;

        if (string.Equals(verb, _contents!.Take.Verb.Name, StringComparison.Ordinal))
            return HandleLootTake(asked, search);

        Lot? targetLot = search.Carried ?? search.Line?.Lot;
        if (targetLot is not Lot lot)
            return new Refusal(RefusalKind.Changed, "That item is no longer there.");

        string key = LotKey(lot);
        if (_inventoryUi is null)
            return new Refusal(RefusalKind.AgainstTheRules, "Inventory actions are unavailable.");
        InventoryPresentation current = _inventoryUi.Read();
        InventoryItemPresentation? row = current.Items.FirstOrDefault(item => item.Key == key);
        if (row is null)
            return new Refusal(RefusalKind.Changed, "That item is no longer in your inventory.");

        if (string.Equals(verb, EquipVerb.Name, StringComparison.Ordinal))
        {
            string? targetSlot = search.ChosenWorn >= 0 && search.ChosenWorn < search.Mine.Worn.Count
                ? search.Mine.Worn[search.ChosenWorn].Place.Id.Value
                : FirstCompatibleSlot(current, row);
            if (targetSlot is null)
                return new Refusal(RefusalKind.AgainstTheRules, row.EquipRefusal ?? "That item cannot be equipped.");
            _inventoryUi.Move(new("inventory-move", current.Revision, key, TargetEquipment: targetSlot));
            _lastActionSaid = _inventoryUi.Message;
            search.LetGo();
            search.Update();
            return _inventoryUi.LastEquipmentChange is not null
                ? null
                : new Refusal(RefusalKind.AgainstTheRules, _inventoryUi.Message);
        }

        if (string.Equals(verb, UnequipVerb.Name, StringComparison.Ordinal))
        {
            int targetGrid = search.OnOwn && search.Chosen >= 0 ? search.Chosen : FirstFreeGridSlot(current);
            _inventoryUi.Move(new("inventory-move", current.Revision, key, TargetGrid: targetGrid));
            _lastActionSaid = _inventoryUi.Message;
            search.LetGo();
            search.Update();
            return _inventoryUi.LastEquipmentChange is not null
                ? null
                : new Refusal(RefusalKind.AgainstTheRules, _inventoryUi.Message);
        }

        if (string.Equals(verb, UseVerb.Name, StringComparison.Ordinal))
        {
            _inventoryUi.Use(new("inventory-use", current.Revision, key));
            _lastActionSaid = _inventoryUi.Message;
            search.LetGo();
            search.Update();
            return null;
        }

        if (string.Equals(verb, InfoVerb.Name, StringComparison.Ordinal))
        {
            _inventoryUi.Inspect(new("inventory-inspect", current.Revision, key));
            _lastActionSaid = _inventoryUi.Message;
            return null;
        }

        if (string.Equals(verb, DropVerb.Name, StringComparison.Ordinal))
        {
            ulong amount = asked.Much is double m && m >= 1 ? (ulong)Math.Min(lot.Count, Math.Round(m)) : Math.Max(1UL, search.Many);
            _inventoryUi.Drop(new("inventory-drop", current.Revision, key, Amount: amount));
            _lastActionSaid = _inventoryUi.Message;
            search.LetGo();
            search.Update();
            return _inventoryUi.Message.StartsWith("Dropped ", StringComparison.Ordinal)
                ? null
                : new Refusal(RefusalKind.AgainstTheRules, _inventoryUi.Message);
        }

        return new Refusal(RefusalKind.NoSuchCommand, $"Unsupported pack action '{verb}'.");
    }

    private Refusal? HandleLootTake(Asked asked, Search search)
    {
        if (_lootUi is null || _lootActions is null)
            return new Refusal(RefusalKind.AgainstTheRules, "No container is open.");
        LootPresentation? loot = _lootUi.Read();
        if (loot is null)
        {
            search.Close();
            return new Refusal(RefusalKind.Changed, "That container is no longer open.");
        }
        if (string.Equals(asked.To, "all", StringComparison.OrdinalIgnoreCase))
        {
            _lootActions.TakeAll(new("loot-take-all", loot.Revision, Container: loot.Container));
            _lastActionSaid = _lootUi.Message;
            search.LetGo();
            search.Update();
            return null;
        }
        Lot? targetLot = search.Carried ?? search.Line?.Lot;
        if (targetLot is not Lot lot)
            return new Refusal(RefusalKind.Changed, "That item is no longer in the container.");
        string key = LotKey(lot);
        ulong amount = asked.Much is double m && m >= 1 ? (ulong)Math.Min(lot.Count, Math.Round(m)) : Math.Max(1UL, search.Many);
        _lootActions.Take(new("loot-take", loot.Revision, key, Container: loot.Container, Amount: amount));
        _lastActionSaid = _lootUi.Message;
        search.LetGo();
        search.Update();
        return _lootUi.Message.StartsWith("Cannot ", StringComparison.Ordinal)
            ? new Refusal(RefusalKind.AgainstTheRules, _lootUi.Message)
            : null;
    }

    private static string LotKey(in Lot lot) =>
        lot.Unique is EntityId entity
            ? DaggerfallInventoryPresentation.UniqueKey(entity.Value)
            : DaggerfallInventoryPresentation.StackKey(lot.Stack!);

    private static string? FirstCompatibleSlot(InventoryPresentation current, InventoryItemPresentation row)
    {
        if (!row.CanEquip || row.CompatibleSlots.Length == 0) return null;
        foreach (string slot in row.CompatibleSlots)
            if (current.Slots.Any(s => s.Id == slot && s.ItemKey is null))
                return slot;
        return row.CompatibleSlots[0];
    }

    private static int FirstFreeGridSlot(InventoryPresentation current)
    {
        HashSet<int> used = [.. current.Items.Where(i => i.GridSlot is not null).Select(i => i.GridSlot!.Value)];
        for (int i = 0; i < 256; i++)
            if (!used.Contains(i)) return i;
        return 0;
    }

    private InventoryItemPresentation? FindItemRow(in Lot lot)
    {
        if (_inventoryUi is null) return null;
        string key = LotKey(lot);
        return _inventoryUi.Read().Items.FirstOrDefault(item => item.Key == key);
    }

    private string? PictureOf(in Lot lot)
    {
        if (FindItemRow(lot) is { Icon: { Length: > 0 } icon })
            return icon;
        if (_lootUi?.Read() is { } loot)
        {
            string key = LotKey(lot);
            if (loot.Items.FirstOrDefault(item => item.Key == key) is { Icon: { Length: > 0 } lootIcon })
                return lootIcon;
        }
        return null;
    }

    private string CategoryOf(in Lot lot)
    {
        if (!_definitions.TryResolveItem(new DaggerfallItemId(lot.Item.Value), out DaggerfallItemDefinition? def))
            return DaggerfallInventoryPresentation.OtherCategory;
        DaggerfallItemInstanceMetadata? meta = MetadataOf(lot);
        return DaggerfallInventoryPresentation.Category(def, meta);
    }

    private DaggerfallItemInstanceMetadata? MetadataOf(in Lot lot)
    {
        try
        {
            if (lot.Unique is EntityId entity)
                return _instances.RequireUnique(_containers.Entities.IdentityOf(entity).Value);
            if (lot.Stack is InventoryStackId stack)
            {
                DaggerfallItemOwner owner = DaggerfallItemOwnership.Of(_containers.Entities, lot.In);
                return _instances.RequireStack(owner, stack);
            }
        }
        catch (Exception)
        {
            return null;
        }
        return null;
    }

    private string LabelOf(in Lot lot)
    {
        if (!_definitions.TryResolveItem(new DaggerfallItemId(lot.Item.Value), out DaggerfallItemDefinition? def))
            return lot.Item.Value;
        DaggerfallItemInstanceMetadata? meta = MetadataOf(lot);
        return meta is not null
            ? DaggerfallItemNames.Label(_definitions, def, meta)
            : def.Template?.Name ?? def.Id.Value;
    }

    private (double Has, double Most) PlayerLoadKilograms()
    {
        DaggerfallEncumbrance load = _encumbrance.Read();
        return (load.CurrentKilograms, load.MaximumKilograms);
    }

    private static readonly (string Id, string Label, int Column, int Row)[] GearLayout =
    [
        ("head", "Helm", 0, 0), ("right-arm", "Right pauldron", 0, 1), ("left-arm", "Left pauldron", 0, 2),
        ("chest-armor", "Cuirass", 0, 3), ("gloves", "Gauntlets", 0, 4), ("legs-armor", "Greaves", 0, 5), ("feet", "Feet", 0, 6),
        ("cloak1", "Cloak", 1, 0), ("cloak2", "Second cloak", 1, 1), ("chest-clothes", "Chest clothing", 1, 2),
        ("legs-clothes", "Leg clothing", 1, 3), ("right-hand", "Right hand", 1, 4), ("left-hand", "Left hand", 1, 5),
        ("amulet0", "Amulet", 0, 7), ("amulet1", "Second amulet", 1, 7),
        ("bracelet0", "Bracelet", 0, 8), ("bracelet1", "Second bracelet", 1, 8),
        ("ring0", "Ring", 0, 9), ("ring1", "Second ring", 1, 9),
        ("bracer0", "Bracer", 0, 10), ("bracer1", "Second bracer", 1, 10),
        ("mark0", "Mark", 0, 11), ("mark1", "Second mark", 1, 11),
        ("crystal0", "Crystal", 0, 12), ("crystal1", "Second crystal", 1, 12),
    ];

    private sealed class DaggerfallWearRules(DaggerfallWorldsPackHost owner) : IWearRules
    {
        private IReadOnlyList<EquipmentSlotDefinition>? _slots;

        public IReadOnlyList<EquipmentSlotDefinition> PlacesOf(ActorId who) =>
            _slots ??= owner._definitions.EquipmentSlots.Values.Select(DaggerfallActorFactory.ToManagedSlot).ToArray();

        public string? WhyNot(ActorId who, in Lot lot) =>
            owner.FindItemRow(lot) is { CanEquip: false } row ? row.EquipRefusal ?? "Cannot equip that." : null;
    }

    private sealed class DaggerfallGearRules(DaggerfallWorldsPackHost owner) : IGearRules
    {
        private IReadOnlyList<GearPlace>? _places;

        public IReadOnlyList<GearPlace> Places => _places ??= BuildPlaces();

        private List<GearPlace> BuildPlaces()
        {
            List<GearPlace> places = [];
            foreach ((string id, string label, int column, int row) in GearLayout)
            {
                if (owner._definitions.EquipmentSlots.ContainsKey(new DaggerfallEquipmentSlotId(id)))
                    places.Add(new GearPlace(EngineEquipmentSlotId.Parse(id), label, column, row));
            }
            return places;
        }

        public Verb? PutsOn(in Lot lot)
        {
            if (lot.Unique is null) return null;
            return owner._definitions.TryResolveItem(new DaggerfallItemId(lot.Item.Value), out DaggerfallItemDefinition? def)
                && def.Equipment is not null
                    ? EquipVerb
                    : null;
        }

        public Verb TakesOff => UnequipVerb;
    }

    private sealed class DaggerfallPackUseRules(DaggerfallWorldsPackHost owner) : IPackUseRules
    {
        public IReadOnlyList<Verb> Verbs { get; } = [EquipVerb, UnequipVerb, UseVerb, InfoVerb, DropVerb];

        public void Offer(in Asking asking, in Lot lot, List<Use> uses)
        {
            InventoryItemPresentation? row = owner.FindItemRow(lot);
            if (row is null) return;
            bool worn = row.EquippedSlots.Length > 0;
            if (worn)
            {
                uses.Add(new Use(UnequipVerb, "Unequip"));
            }
            else if (row.CompatibleSlots.Length > 0)
            {
                uses.Add(new Use(EquipVerb, "Equip")
                {
                    WhyNot = row.CanEquip ? null : row.EquipRefusal ?? "Cannot equip that.",
                });
            }
            if (row.CanUse)
                uses.Add(new Use(UseVerb, row.Lit == true ? "Extinguish" : row.Lit == false ? "Light" : "Use"));
            uses.Add(new Use(InfoVerb, "Info"));
            if (!worn)
                uses.Add(new Use(DropVerb, "Drop") { WhyNot = row.DropRefusal });
        }

        public string? Do(in Asking asking, Verb verb, in Lot lot, ulong many) => null;
        public bool UsesUp(Verb verb, in Lot lot) => false;
    }

    private sealed class DaggerfallPackWords(DaggerfallWorldsPackHost owner) : IPackWords
    {
        public string Title(Search search, bool own) => own ? "Your pack" : owner._openTitle ?? "Loot";

        public string Call(in SearchLine line) => owner.LabelOf(line.Lot);

        public string? Picture(in SearchLine line) => owner.PictureOf(line.Lot);

        public string About(in SearchLine line)
        {
            if (!owner._definitions.TryResolveItem(new DaggerfallItemId(line.Lot.Item.Value), out DaggerfallItemDefinition? def))
                return "";
            DaggerfallItemInstanceMetadata? meta = owner.MetadataOf(line.Lot);
            double kg = DaggerfallEncumbrancePolicy.UnitKilograms(def, meta) * line.Lot.Count;
            return string.Create(CultureInfo.InvariantCulture, $"{kg:0.##} kg");
        }

        public string Holds(Search search, bool own)
        {
            if (own)
            {
                (double has, double most) = owner.PlayerLoadKilograms();
                return string.Create(CultureInfo.InvariantCulture, $"{has:0.#} / {most:0.#} kg");
            }
            int count = search.Inside.Count;
            return count == 0 ? "Empty" : count == 1 ? "1 item" : $"{count} items";
        }

        public (double Has, double Most)? Load(Search search, bool own) => own ? owner.PlayerLoadKilograms() : null;

        public IReadOnlyList<string> Wears(Search search)
        {
            List<string> lines = [];
            if (owner._currency?.Read() is { } funds)
                lines.Add($"{funds.Gold} gold");
            (double has, double most) = owner.PlayerLoadKilograms();
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"Load {has:0.#} / {most:0.#} kg"));
            return lines;
        }

        public string Sort(Search search, bool own) => "Sort pack";
    }

    private sealed class DaggerfallPackContentRules(DaggerfallWorldsPackHost owner) : IContentRules
    {
        public string Write(Container container) => "";
        public void Read(Container container, string written) { }
        public string Call(in Lot lot) => owner.LabelOf(lot);

        public int Compare(in Lot one, in Lot other)
        {
            int cat = CategoryRank(owner.CategoryOf(one)).CompareTo(CategoryRank(owner.CategoryOf(other)));
            if (cat != 0) return cat;
            int label = string.Compare(owner.LabelOf(one), owner.LabelOf(other), StringComparison.CurrentCultureIgnoreCase);
            return label != 0 ? label : string.CompareOrdinal(one.Key, other.Key);
        }

        private static int CategoryRank(string category) => category switch
        {
            "weapons-armor" => 0,
            "magic-items" => 1,
            DaggerfallInventoryPresentation.OtherCategory => 2,
            "ingredients" => 3,
            _ => 4,
        };

        public void Warn(string what) { }
    }

    private sealed class PackActorMaker : IActorMaker<object, object>
    {
        public void Make(ActorId who, Actor actor, WorldsActorOrigin origin, object? kept, object? notes) { }
        public object? Read(ActorId who, Actor actor, WorldsActorOrigin origin) => null;
    }

    private sealed class PackRosterRules : IRosterRules
    {
        public Ground GroundAt(in Spot spot) => default;
        public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
        public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    }

    private sealed class PackUseRules : IUseRules
    {
        public void Told(in Used used) { }
        public void Warn(string what) { }
    }
}
