using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Conversing;
using RustyWorlds.Handling;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;
using RustyWorlds.Reading;
using RustyWorlds.Walking;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Inventory;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldsActorOrigin = RustyWorlds.Actors.ActorOrigin;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Owns Daggerfall's Rusty Worlds shared UI shells (<see cref="JournalPage"/>, <see cref="TalkPage"/>,
/// and <see cref="PackPage"/>; DEC-14). Each shell writes its canonical projection into the HUD snapshot
/// and dispatches its declared Engine input intent (<c>worlds.journal</c>, <c>worlds.talk</c>,
/// <c>worlds.pack</c>) directly against Daggerfall's authoritative owners.
/// </summary>
internal sealed class DaggerfallWorldsUiShells
{
    private readonly DaggerfallBookNotebook _notebook;
    private readonly DaggerfallActivationPanel _activation;
    private readonly Func<DaggerfallDialogueService?> _dialogue;
    private readonly DaggerfallContainers _containers;
    private readonly MechanicsInventoryCoordinator _inventory;
    private readonly DaggerfallDefinitions _definitions;
    private readonly DaggerfallItemInstances _instances;
    private readonly DaggerfallEncumbrancePolicy _encumbrance;
    private readonly PlayerActorState _player;
    private readonly ISpatialService _spatial;
    private readonly Func<SpatialSession> _spatialSession;
    private readonly DaggerfallQuestInstances? _quests;
    private readonly DaggerfallQuestTextContext? _questTexts;
    private readonly World.DaggerfallWorldTime? _time;
    private readonly DaggerfallSocialJournalProjection? _socialJournal;
    private readonly Action<string?>? _openBank;

    private readonly JournalPage _journalPage = new();
    private readonly TalkPage _talkPage = new();
    private readonly TalkView _talkView;
    private readonly PackPage _packPage;
    private readonly DaggerfallTalkRules _talkRules;

    private Search? _packSearch;
    private SpatialSession? _packSession;
    private string _journalSaid = "";
    private string _talkSaid = "";
    private string? _lastTalkReply;
    private string _packSaid = "";
    private string? _activeService;
    private string? _syncedDialogueRevision;
    private bool _suspendingForService;

    internal DaggerfallWorldsUiShells(
        DaggerfallBookNotebook notebook,
        DaggerfallActivationPanel activation,
        Func<DaggerfallDialogueService?> dialogue,
        DaggerfallContainers containers,
        MechanicsInventoryCoordinator inventory,
        DaggerfallDefinitions definitions,
        DaggerfallItemInstances instances,
        DaggerfallEncumbrancePolicy encumbrance,
        PlayerActorState player,
        ISpatialService spatial,
        Func<SpatialSession> spatialSession,
        DaggerfallQuestInstances? quests = null,
        DaggerfallQuestTextContext? questTexts = null,
        World.DaggerfallWorldTime? time = null,
        DaggerfallSocialJournalProjection? socialJournal = null,
        Action<string?>? openBank = null)
    {
        _notebook = notebook ?? throw new ArgumentNullException(nameof(notebook));
        _activation = activation ?? throw new ArgumentNullException(nameof(activation));
        _dialogue = dialogue ?? throw new ArgumentNullException(nameof(dialogue));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _encumbrance = encumbrance ?? throw new ArgumentNullException(nameof(encumbrance));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        _spatialSession = spatialSession ?? throw new ArgumentNullException(nameof(spatialSession));
        _quests = quests;
        _questTexts = questTexts;
        _time = time;
        _socialJournal = socialJournal;
        _openBank = openBank;

        _talkRules = new DaggerfallTalkRules(this, _activation, _dialogue, _quests, _openBank);
        _talkView = new TalkView(_talkRules);
        _packPage = new PackPage(new DaggerfallPackWords(this));
    }

    /// <summary>Rusty Worlds <see cref="JournalView"/> over the player's books, quests, relations, and personal notes.</summary>
    internal JournalView JournalView => _notebook.WorldsView;

    /// <summary>Rusty Worlds <see cref="TalkView"/> over the active NPC conversation.</summary>
    internal TalkView TalkView => _talkView;

    /// <summary>Rusty Worlds <see cref="Search"/> over the player's carried pack.</summary>
    internal Search PackSearch => EnsurePackSearch();

    /// <summary>Whether any Worlds UI shell (Journal, Talk, or Pack) is currently open and holding the world.</summary>
    internal bool IsAnyOpen => _notebook.WorldsView.IsOpen || _talkView.IsOpen || _packSearch is { IsOpen: true };

    /// <summary>The non-talk NPC service page currently open (e.g. <c>trade</c>, <c>training</c>, <c>tavern</c>), or null when talking.</summary>
    internal string? ActiveService => _activeService;

    /// <summary>Opens the Worlds journal list (active quests, finished quests, relations, books, and notes).</summary>
    internal void OpenJournal()
    {
        _journalSaid = "";
        SyncJournalEntries();
        _notebook.WorldsView.Open();
    }

    /// <summary>Opens the Worlds journal directly on a retained book.</summary>
    internal Refusal? OpenBook(int bookId)
    {
        _journalSaid = "";
        _notebook.Open(bookId);
        SyncJournalEntries();
        _notebook.WorldsView.Open();
        return _notebook.WorldsView.Open($"book:{bookId}");
    }

    /// <summary>Opens the Worlds talk shell for the active Daggerfall dialogue.</summary>
    internal Refusal? OpenTalk()
    {
        DaggerfallDialogueView? active = _activation.View.Dialogue;
        if (active is null)
            return new Refusal(RefusalKind.AgainstTheRules, "You aren't talking to anyone.");
        _activeService = null;
        _syncedDialogueRevision = active.Revision;
        _lastTalkReply = null;
        _talkSaid = _quests?.ReadOffer() is { } offer
            ? offer.Text
            : active.Reply is { Length: > 0 } reply
                ? reply
                : active.Greeting;
        _talkRules.ResetAsked(active.TargetLabel);
        return _talkView.Open(active.TargetLabel);
    }

    /// <summary>Suspends Worlds Talk to show a non-talk NPC service screen without ending the conversation.</summary>
    internal void EnterService(string serviceId)
    {
        _activeService = serviceId;
        if (_talkView.IsOpen)
        {
            _suspendingForService = true;
            try { _talkView.Close(); }
            finally { _suspendingForService = false; }
        }
    }

    /// <summary>Returns from a non-talk NPC service screen back into Worlds Talk for the live conversation.</summary>
    internal Refusal? ReturnToTalk()
    {
        _activeService = null;
        return OpenTalk();
    }

    /// <summary>
    /// Keeps Worlds Talk synchronized with live Daggerfall dialogue activation: opening an NPC conversation
    /// enters Worlds Talk automatically, and ending it closes both Worlds Talk and any active service page.
    /// </summary>
    internal void SyncDialogueLifecycle()
    {
        DaggerfallDialogueView? active = _activation.View.Dialogue;
        if (active is null)
        {
            _syncedDialogueRevision = null;
            _activeService = null;
            if (_talkView.IsOpen)
            {
                _suspendingForService = true;
                try { _talkView.Close(); }
                finally { _suspendingForService = false; }
            }
            return;
        }
        if (!_talkView.IsOpen && _activeService is null && !string.Equals(_syncedDialogueRevision, active.Revision, StringComparison.Ordinal))
            _ = OpenTalk();
    }

    /// <summary>Updates Worlds Talk's displayed reply after a companion dialogue action (tone change, donation, or close).</summary>
    internal void SyncDialogueOutcome(string? outcomeMessage = null)
    {
        DaggerfallActivationView view = _activation.View;
        if (view.Dialogue is null)
        {
            SyncDialogueLifecycle();
            return;
        }
        if (!_talkView.IsOpen) return;
        string? reply = _quests?.ReadOffer() is { } offer
            ? offer.Text
            : view.Dialogue.Reply is { Length: > 0 } currentReply
                ? currentReply
                : outcomeMessage is { Length: > 0 } message
                    ? message
                    : view.Message;
        if (!string.IsNullOrEmpty(reply)) _talkSaid = reply;
    }

    /// <summary>Opens the Worlds pack shell over the player's live inventory container.</summary>
    internal Refusal? OpenPack()
    {
        _packSaid = "";
        return EnsurePackSearch().ShowPack();
    }

    /// <summary>Closes any open Worlds UI shells.</summary>
    internal void CloseAll()
    {
        if (_notebook.WorldsView.IsOpen) _notebook.WorldsView.Close();
        if (_talkView.IsOpen) _talkView.Close();
        if (_packSearch is { IsOpen: true }) _packSearch.Close();
        _journalSaid = "";
        _talkSaid = "";
        _lastTalkReply = null;
        _packSaid = "";
    }

    /// <summary>Writes the Worlds journal projection into <paramref name="values"/>, or null while closed.</summary>
    internal uint WriteJournal(UiValueBuilder values)
    {
        if (_notebook.WorldsView.IsOpen) SyncJournalEntries();
        _notebook.WorldsView.Look();
        return _journalPage.Write(values, _notebook.WorldsView, _journalSaid, "Arrows: move · Enter: open · Esc: back");
    }

    private void SyncJournalEntries()
    {
        List<Text> entries = [];
        if (_quests is not null && _questTexts is not null && _time is not null)
        {
            DaggerfallQuestJournalPresentation journal = _quests.ReadPresentation(_questTexts.For, _time.Calendar).Journal;
            foreach (DaggerfallQuestJournalGroup group in journal.Active)
            {
                string body = string.Join("\n\n", group.Entries.Select(e => e.Text));
                entries.Add(new Text($"quest-active:{group.InstanceId}", group.Title, body)
                {
                    By = group.Deadline ?? string.Empty,
                    Under = "Active Quests",
                });
            }
            foreach (DaggerfallFinishedQuestJournalGroup group in journal.Finished)
            {
                string body = string.Join("\n\n", group.Entries.Select(e => e.Text));
                entries.Add(new Text($"quest-finished:{group.InstanceId}", group.Title, body)
                {
                    By = group.Status,
                    Under = "Finished Quests",
                });
            }
        }
        if (_socialJournal?.Read() is { } social
            && (social.Households.Count > 0 || social.Vouches.Count > 0 || social.Factions.Count > 0))
        {
            List<string> sections = [];
            if (social.Households.Count > 0)
                sections.Add("Households & Feuds\n" + string.Join("\n", social.Households.Select(h =>
                    h.SettlementHint is { Length: > 0 } hint ? $"{h.Name} ({h.Tier}): {h.Status} — {hint}" : $"{h.Name} ({h.Tier}): {h.Status}")));
            if (social.Vouches.Count > 0)
                sections.Add("Introductions & Vouches\n" + string.Join("\n", social.Vouches.Select(v =>
                    $"{v.TargetName} (via {v.VoucherName}): {v.Kind} — {v.Status}")));
            if (social.Factions.Count > 0)
                sections.Add("Standings\n" + string.Join("\n", social.Factions.Select(f =>
                    string.IsNullOrEmpty(f.Detail) ? $"{f.Name}: {f.Standing}" : $"{f.Name}: {f.Standing} ({f.Detail})")));
            entries.Add(new Text("social:relations", "Relations & Standings", string.Join("\n\n", sections))
            {
                Under = "Relations",
            });
        }
        _notebook.SyncEntries(entries);
    }

    /// <summary>Writes the Worlds talk projection into <paramref name="values"/>, or null while closed.</summary>
    internal uint WriteTalk(UiValueBuilder values)
    {
        SyncDialogueLifecycle();
        if (_talkView.IsOpen)
        {
            Refusal? lost = _talkView.Look();
            if (lost is not null) _talkSaid = lost.Why;
            else if (string.IsNullOrEmpty(_talkSaid) && _quests?.ReadOffer() is { } offer) _talkSaid = offer.Text;
        }
        return _talkPage.Write(values, _talkView, said: _talkSaid, keys: "1–9 or Enter: ask · Esc: leave");
    }

    /// <summary>Writes the Worlds pack projection into <paramref name="values"/>, or null while closed.</summary>
    internal uint WritePack(UiValueBuilder values)
    {
        if (_packSearch is { IsOpen: true } search)
        {
            Refusal? changed = search.Update();
            if (changed is not null) _packSaid = changed.Why;
        }
        return _packPage.Write(values, _packSearch, _packSaid, "Click: select · Drag: arrange · Esc: close");
    }

    /// <summary>Handles <c>worlds.journal</c>, <c>worlds.talk</c>, or <c>worlds.pack</c> input intents.</summary>
    internal bool TryHandle(in ProductInputEvent input)
    {
        if (_journalPage.Do(_notebook.WorldsView, input, out Refusal? journalRefusal))
        {
            _journalSaid = journalRefusal?.Why ?? "";
            _notebook.SyncFromWorldsJournal();
            return true;
        }
        if (JournalPage.Intent.Matches(input))
            return true;

        _lastTalkReply = null;
        if (_talkPage.Do(_talkView, input, out Refusal? talkRefusal))
        {
            if (!_talkView.IsOpen)
                _talkSaid = "";
            else if (talkRefusal is not null)
                _talkSaid = talkRefusal.Why;
            else if (_lastTalkReply is not null)
                _talkSaid = _lastTalkReply;
            return true;
        }

        if (PackPage.Intent.Matches(input))
        {
            Search search = EnsurePackSearch();
            if (_packPage.Do(search, input, out Refusal? packRefusal))
                _packSaid = packRefusal?.Why ?? "";
            return true;
        }
        return false;
    }

    private Search EnsurePackSearch()
    {
        SpatialSession current = _spatialSession();
        if (_packSearch is not null && ReferenceEquals(_packSession, current))
            return _packSearch;

        _packSession = current;
        EntityStore store = new();
        store.Register(EngineComponentTypes.Transform);
        PackRosterRules rosterRules = new();
        PackActorMaker maker = new();
        Ledger<object, object> ledger = new(maker);
        Roster roster = new(store, ledger, rosterRules);
        Things things = new(store, rosterRules, _ => { });
        Barriers barriers = new(_spatial, current);
        Contents contents = new(things, ledger, roster, _containers.Inner, new DaggerfallPackContentRules(this));
        Uses uses = new(ledger, roster, barriers, new PackUseRules());

        ActorId playerId = roster.Make(WorldsActorOrigin.Made("player"), new Spot("daggerfall", Vector3.Zero));
        roster.Step(0);
        if (roster.TryGet(playerId, out Actor? playerActor))
        {
            DaggerfallContainer packContainer = new(_inventory.Component.Owner);
            HoldsThings pack = new(contents, packContainer, playerId)
            {
                Layout = new PackLayout(columns: 6, least: 24),
            };
            playerActor.Add(pack);
        }

        _packSearch = new Search(uses, contents, playerId, _ => null)
        {
            Filters =
            [
                new PackFilter("Weapons & armour", lot => CategoryOf(lot) == "weapons-armor"),
                new PackFilter("Magic items", lot => CategoryOf(lot) == "magic-items"),
                new PackFilter("Clothing & misc", lot => CategoryOf(lot) == DaggerfallInventoryPresentation.OtherCategory),
                new PackFilter("Ingredients", lot => CategoryOf(lot) == "ingredients"),
            ],
        };
        return _packSearch;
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
                return _instances.RequireStack(DaggerfallItemOwner.Player, stack);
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

    private sealed class DaggerfallTalkRules(
        DaggerfallWorldsUiShells owner,
        DaggerfallActivationPanel activation,
        Func<DaggerfallDialogueService?> dialogue,
        DaggerfallQuestInstances? quests,
        Action<string?>? openBank) : ITalkViewRules
    {
        private readonly HashSet<string> _asked = new(StringComparer.Ordinal);
        private readonly List<(string TopicKey, DaggerfallDialogueTopicOption Option)> _indexed = [];
        private string? _speaker;

        internal void ResetAsked(string speaker)
        {
            if (!string.Equals(_speaker, speaker, StringComparison.Ordinal))
            {
                _speaker = speaker;
                _asked.Clear();
            }
        }

        public string Name(string id) => activation.View.Dialogue?.TargetLabel ?? id;

        public void Topics(string id, List<TalkTopic> into)
        {
            _indexed.Clear();
            DaggerfallDialogueView? current = activation.View.Dialogue;
            if (current is null) return;
            if (quests?.ReadOffer() is not null)
            {
                into.Add(new TalkTopic("offer:accept", "Accept quest"));
                into.Add(new TalkTopic("offer:decline", "Decline quest"));
            }
            foreach (DaggerfallPersonService service in current.Services)
            {
                if (string.Equals(service.Id, "talk", StringComparison.Ordinal)) continue;
                into.Add(new TalkTopic($"service:{service.Id}", service.Label));
            }
            if (current.BankAvailable)
                into.Add(new TalkTopic("service:bank", "Bank services"));
            foreach (DaggerfallDialogueTopicOption option in current.Topics)
            {
                string topicId = string.IsNullOrEmpty(option.Key) ? option.Id : $"{option.Id}:{option.Key}";
                _indexed.Add((topicId, option));
                into.Add(new TalkTopic(topicId, option.Label)
                {
                    Asked = _asked.Contains(topicId),
                });
            }
        }

        public TalkReply Ask(string id, string topicId)
        {
            DaggerfallDialogueView? current = activation.View.Dialogue;
            DaggerfallDialogueService? service = dialogue();
            if (current is null || service is null)
                return new TalkReply("") { Ends = true, Refused = new Refusal(RefusalKind.Changed, "The conversation has ended.") };
            if (topicId is "offer:accept" or "offer:decline" && quests?.ReadOffer() is { } offer)
            {
                string answer = quests.AnswerOffer(offer.Identity, accept: topicId == "offer:accept", providerAvailable: true);
                owner._lastTalkReply = answer;
                return new TalkReply(answer);
            }
            if (topicId.StartsWith("service:", StringComparison.Ordinal))
            {
                string serviceId = topicId["service:".Length..];
                if (serviceId == "bank" && current.BankAvailable)
                {
                    openBank?.Invoke(current.Revision);
                    owner.EnterService("bank");
                    owner._lastTalkReply = "Opening bank services.";
                    return new TalkReply("Opening bank services.");
                }
                if (current.Services.Any(s => string.Equals(s.Id, serviceId, StringComparison.Ordinal) && s.Id != "talk"))
                {
                    owner.EnterService(serviceId);
                    owner._lastTalkReply = "";
                    return new TalkReply("");
                }
                return new TalkReply("") { Refused = new Refusal(RefusalKind.Changed, "That service is not offered here.") };
            }
            (string _, DaggerfallDialogueTopicOption option) = _indexed.FirstOrDefault(entry => entry.TopicKey == topicId);
            if (option is null)
                return new TalkReply("") { Refused = new Refusal(RefusalKind.Changed, "That topic is no longer offered.") };
            _asked.Add(topicId);
            ulong? amount = string.Equals(option.Id, "donate", StringComparison.Ordinal) ? 100UL : null;
            DaggerfallActivationOutcome outcome = service.Ask(current.Revision, option.Id, amount, option.Key);
            string reply = quests?.ReadOffer() is { } pendingOffer
                ? pendingOffer.Text
                : activation.View.Dialogue?.Reply ?? outcome.Message;
            owner._lastTalkReply = reply;
            return new TalkReply(reply)
            {
                Ends = activation.View.Dialogue is null,
                Refused = outcome.Applied ? null : new Refusal(RefusalKind.AgainstTheRules, outcome.Message),
            };
        }

        public string? WhyLost(string id) =>
            activation.View.Dialogue is null ? "The conversation has ended." : null;

        public void Part(string id)
        {
            if (owner._suspendingForService) return;
            if (activation.View.Dialogue is { } current && dialogue() is { } service)
                _ = service.End(current.Revision);
            owner._activeService = null;
            owner._syncedDialogueRevision = null;
            _asked.Clear();
        }
    }

    private sealed class DaggerfallPackWords(DaggerfallWorldsUiShells owner) : IPackWords
    {
        public string Title(Search search, bool own) => own ? "Your pack" : "Container";

        public string Call(in SearchLine line) => owner.LabelOf(line.Lot);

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
            if (!own) return "";
            (double has, double most) = owner.PlayerLoadKilograms();
            return string.Create(CultureInfo.InvariantCulture, $"{has:0.#} / {most:0.#} kg");
        }

        public (double Has, double Most)? Load(Search search, bool own) => own ? owner.PlayerLoadKilograms() : null;

        public string Sort(Search search, bool own) => "Sort";
    }

    private sealed class DaggerfallPackContentRules(DaggerfallWorldsUiShells owner) : IContentRules
    {
        public string Write(Container container) => "";
        public void Read(Container container, string written) { }
        public string Call(in Lot lot) => owner.LabelOf(lot);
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
