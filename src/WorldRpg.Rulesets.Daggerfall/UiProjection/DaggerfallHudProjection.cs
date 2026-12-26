using Rusty.Engine;
using Rusty.Engine.Mechanics;
using System.Globalization;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Crime;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Presentation;
using WorldRpg.Kit.Progression;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.World;
using WorldRpg.Rulesets.Daggerfall.Travel;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>Everything one HUD snapshot projects, gathered by the session from the owners that hold it.</summary>
internal sealed record DaggerfallHudFrame(
    PlayerActorState Player,
    PresentationState Presentation,
    ProductMode Mode,
    PlayerControlState Controls,
    PresentationSlots Slots,
    InventoryPresentation? Inventory = null,
    LootPresentation? Loot = null,
    CharacterSheetPresentation? Character = null,
    DaggerfallPanelRequest? PanelRequest = null,
    IReadOnlyList<SaveSlotSummary>? SaveSlots = null,
    string? SaveSlotDiagnostic = null,
    DaggerfallControlSettings? ControlSettings = null,
    string? ControlDiagnostic = null,
    DaggerfallActivationView? Activation = null,
    DaggerfallQuestPresentation? Quests = null,
    DaggerfallNotebookPresentation? Notebook = null,
    DaggerfallTransportPresentation? Transport = null,
    DaggerfallDungeonTextProjection? DungeonText = null,
    DaggerfallDeathView? Death = null,
    DaggerfallRestView? Rest = null,
    DaggerfallExpeditionView? Expedition = null,
    string? SiteName = null,
    DaggerfallLodgingView? Lodging = null,
    DaggerfallMapPresentation? Map = null, DaggerfallDispelView? Dispel = null, DaggerfallIdentifyView? Identify=null, IReadOnlyList<DaggerfallDetectorView>? Detectors = null, DaggerfallSpellbookView? Spells=null, bool CharacterCreationAvailable = true, DaggerfallPropertyView? Property = null, DaggerfallTeleportView? Teleport = null, DaggerfallCreateItemView? CreateItem = null, DaggerfallLegalView? Legal = null,
    DaggerfallCalendar? Calendar = null, IReadOnlyList<DaggerfallActiveEffectView>? Effects = null, string? CinematicSource = null, DaggerfallBreathRead? Breath = null,
    GameBundleChoices? Bundles = null)
{
    /// <summary>The world map, while the page shows it.</summary>
    internal DaggerfallWorldMapView? WorldMap { get; init; }
    internal bool ActionDrivenTime { get; init; }
    internal bool TimeHeld { get; init; }
    /// <summary>What the open map panel says where the player's place has no map; null while it shows one or is closed.</summary>
    internal string? MapAbsence { get; init; }
    /// <summary>The weapon the player holds, drawn or sheathed.</summary>
    internal DaggerfallWeaponView? Weapon { get; init; }
    /// <summary>What use would do to the aimed target, while playing.</summary>
    internal DaggerfallInteractionPromptView? Prompt { get; init; }
    /// <summary>The device the player last pressed on ("keyboard" or "controller"), whose bindings the HUD names.</summary>
    internal string InputDevice { get; init; } = "keyboard";
    /// <summary>The host's loading screen, whose state the snapshot carries; null when the host shows none.</summary>
    internal LoadingScreen? Loading { get; init; }
    /// <summary>
    /// The image each full screen (<see cref="DaggerfallUiArt.Screens"/>) is drawn with in the art set drawn: its refreshed
    /// painting, or the classic screen itself.
    /// </summary>
    internal IReadOnlyDictionary<string, string> Screens { get; init; } = new Dictionary<string, string>();
    /// <summary>The line Help offers the tutorial with, or null when the game has none.</summary>
    internal string? TutorialOffer { get; init; }
    internal bool TutorialRunning { get; init; }
    /// <summary>The tutorial page that is up, holding the world, or null.</summary>
    internal DaggerfallTutorialView? Tutorial { get; init; }
    /// <summary>The command radial's commands, in ring order.</summary>
    internal IReadOnlyList<DaggerfallRadialCommand> Radial { get; init; } = [];
    /// <summary>The developer's input readout while it is on, or null.</summary>
    internal DaggerfallInputReadoutView? Readout { get; init; }
    /// <summary>Quit as the menus show it, or null where the product cannot quit.</summary>
    internal DaggerfallQuitView? Quit { get; init; }
    /// <summary>The open in-world Town Notice Board modal, or null when closed.</summary>
    internal DaggerfallNoticeBoardUiView? NoticeBoard { get; init; }
    /// <summary>Character-relevant social relations, feuds, vouches, and standings for the journal's Relations tab.</summary>
    internal DaggerfallSocialJournalView? SocialJournal { get; init; }
    /// <summary>Active non-blocking comic speech bubbles anchored near speaking hostile/vendetta NPCs (Den #11164).</summary>
    internal IReadOnlyList<DaggerfallSpeechBubbleView>? SpeechBubbles { get; init; }
}

/// <summary>Daggerfall's ordered HUD resource selection and wire projection.</summary>
internal sealed class DaggerfallHudProjection(IUiService ui, IReadOnlyList<DaggerfallHudResourceDefinition> resources, ResolvedCompositionIdentity? compositionIdentity, DaggerfallUiArt? uiArt = null) : IDisposable
{
    private readonly UiStream _hud = ui.OpenStream(new UiStreamRequest("dagger.hud", "dagger.ui.snapshot.v1"));
    // One builder, cleared each update, and a publisher that sends the snapshot only when it changed.
    private readonly UiValueBuilder _builder = new();
    private UiProjectionPublisher? _publisher;

    // The art a snapshot carries is worth a few hundred kilobytes, so it travels when it is new or
    // asked for rather than on every admitted update. The UI keeps the block and asks again with the
    // revision it holds when it does not have the one the snapshot names.
    private bool _artPending = true;

    /// <summary>Publishes the current UI art on the next snapshot because the DOM asked for it.</summary>
    internal void RequestArt() => _artPending = true;

    /// <summary>
    /// Publishes the art the DOM asked for by revision: the demanded block when that is the revision it lacks,
    /// else everything.
    /// </summary>
    internal void RequestArt(string revision)
    {
        if (uiArt is not null && revision == uiArt.DemandedRevision) _demandedPending = true;
        else _artPending = true;
    }

    private bool _demandedPending = true;
    private int _demandedSent;

    /// <summary>The authored pad layout, against which the controls screen reads each action's controller buttons.</summary>
    internal IReadOnlyList<WorldRpg.Kit.Controls.ControllerActionBinding> PadActions { get; init; } = [];

    /// <summary>Whether the bundle carries a refreshed art set, so the player can choose classic art over it.</summary>
    internal bool RefreshedArt { get; init; }

    /// <summary>The game's help pages, whose controls the DOM names by the bindings of the device in use.</summary>
    internal IReadOnlyList<DaggerfallHelpPage> Help { get; init; } = [];

    internal void Publish(DaggerfallHudFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var (player, presentation, mode, controls, slots, inventory, loot, character, panelRequest,
            saveSlots, saveSlotDiagnostic, controlSettings, controlDiagnostic, activation, quests, notebook, transport,
            dungeonText, death, rest, expedition, siteName, lodging, map, dispel, identifyView, detectors, spells, _, _, _, _, _, calendar, effects, cinematicSource, _, bundles) = frame;
        UiValueBuilder builder = _builder;
        builder.Clear();
        uint[] rows = resources.Select(resource => ResourceRow(builder, player, resource)).ToArray();
        (string Key, uint Value)[] fields =
        [
            ("loading", frame.Loading?.Write(builder) ?? builder.Null()),
            ("timeControl", builder.Object(("enabled", builder.Boolean(frame.ActionDrivenTime)), ("held", builder.Boolean(frame.TimeHeld)))),
            ("legal", frame.Legal is not { } legal ? builder.Null() : builder.Object(
                ("revision", builder.String(legal.Revision)), ("phase", builder.String(legal.Phase)),
                ("title", builder.String(legal.Title)), ("message", builder.String(legal.Message)),
                ("charges", builder.Array(legal.Charges.Select(builder.String).ToArray())),
                ("choices", builder.Array(legal.Choices.Select(choice => builder.Object(("id", builder.String(choice.Id)), ("label", builder.String(choice.Label)))).ToArray())))),
            ("dispel", dispel is null ? builder.Null() : builder.Object(("revision", builder.String(dispel.Revision)),
                ("options", builder.Array(dispel.Options.Select(option => builder.Object(("id", builder.String(option.Id)), ("label", builder.String(option.Label)))).ToArray())))),
            // Detected contacts are marks on the compass: each bearing is clockwise from north like the
            // view's yaw, with the distance and direction worded here.
            ("detectors", builder.Array((detectors ?? []).Select(source => builder.Object(
                ("source", builder.String(source.Source)), ("kind", builder.String(source.Kind)),
                ("label", builder.String(DaggerfallHudText.DetectorLabel(source.Kind))),
                ("contacts", builder.Array(source.Contacts.Select(contact => builder.Object(
                    ("kind", builder.String(contact.Kind)), ("id", builder.String(contact.Id)), ("label", builder.String(contact.Label)),
                    ("distance", builder.Number(contact.Distance)), ("bearingRadians", builder.Number(contact.BearingRadians)),
                    ("distanceLabel", builder.String(DaggerfallHudText.Distance(contact.Distance))),
                    ("direction", builder.String(DaggerfallCompass.Word((float)contact.BearingRadians))),
                    ("items", builder.Array(contact.Items.Select(item => builder.Object(("id", builder.String(item.Id)),
                        ("definition", builder.String(item.Definition)), ("quantity", builder.Number(checked((long)item.Quantity))))).ToArray())))).ToArray())))).ToArray())),
            ("identify", frame.Identify is not { } identify ? builder.Null() : builder.Object(
                ("revision",builder.String(identify.Revision)),("cost",builder.Number(identify.Cost)),
                ("options",builder.Array(identify.Options.Select(option=>builder.Object(("id",builder.String(option.Id)),("label",builder.String(option.Label)))).ToArray())))),
            ("spells",frame.Spells is null ? builder.Null() : builder.Object(
                ("available",builder.Array(frame.Spells.Available.Select(spell=>builder.Object(("key",builder.String(spell.Key)),
                    ("name",builder.String(spell.Name)),("cost",builder.Number(spell.Cost)),("canCast",builder.Boolean(spell.CanCast)),
                    ("icon",builder.Number(spell.Icon)),("school",builder.String(spell.School)))).ToArray())),
                ("icons",SpellIcons(builder, frame.Spells.Art?.Icons)),
                ("selectors",SpellSelectors(builder, frame.Spells.Art)),
                ("schools",builder.Array(DaggerfallSpellConstruction.Schools.Select(school=>builder.Object(
                    ("id",builder.String(school.Id)),("label",builder.String(school.Label)))).ToArray())),
                ("ready",frame.Spells.Ready is null ? builder.Null() : builder.String(frame.Spells.Ready)),
                ("result",builder.String(frame.Spells.Result)),
                ("sale", frame.Spells.Sale is not { } sale ? builder.Null() : builder.Object(
                    ("revision", builder.String(sale.Revision)), ("provider", builder.String(sale.Provider)),
                    ("offers", builder.Array(sale.Offers.Select(offer => builder.Object(
                        ("key", builder.String(offer.Key)), ("name", builder.String(offer.Name)),
                        ("castingCost", builder.Number(offer.CastingCost)), ("price", builder.Number(checked((long)offer.Price))),
                        ("known", builder.Boolean(offer.Known)),
                        ("priceBreakdown", PriceBreakdown(builder, offer.PriceBreakdown)))).ToArray())))),
                ("summoning", frame.Spells.Summoning is not { } summon ? builder.Null() : builder.Object(
                    ("revision",builder.String(summon.Revision)),("provider",builder.String(summon.Provider)),
                    ("offerRevision",summon.OfferRevision is null ? builder.Null() : builder.String(summon.OfferRevision)),
                    ("prince",summon.Prince is null ? builder.Null() : builder.String(summon.Prince)),
                    ("message",summon.Message is null ? builder.Null() : builder.String(summon.Message)),
                    ("diagnostics",builder.Array(summon.Diagnostics.Select(builder.String).ToArray())),
                    ("quote",summon.Quote is not { } quote ? builder.Null() : builder.Object(
                        ("key",builder.String(quote.Key)),("name",builder.String(quote.Name)),("quest",builder.String(quote.Quest)),
                        ("gold",builder.Number(checked((long)quote.Gold))),("eligible",builder.Boolean(quote.Eligible)),
                        ("reason",quote.Reason is null ? builder.Null() : builder.String(DaggerfallSummoningPanel.OutcomeText(quote.Reason))))))),
                ("maker", frame.Spells.Maker is not { } spellMaker ? builder.Null() : SpellMaker(builder, spellMaker, frame.Spells.Art)),
                ("itemMaker", frame.Spells.ItemMaker is not { } itemMaker ? builder.Null() : ItemMaker(builder, itemMaker)),
                ("potionMaker", frame.Spells.PotionMaker is not { } potionMaker ? builder.Null() : PotionMaker(builder, potionMaker)),
                ("information", frame.Spells.Information is not { } information ? builder.Null() : builder.Object(
                    ("key", builder.String(information.Key)), ("name", builder.String(information.Name)),
                    ("element", builder.String(information.Element)), ("target", builder.String(information.Target)),
                    ("rangeType", builder.Number(information.RangeType)), ("elementType", builder.Number(information.ElementType)),
                    ("details", builder.Array(information.Details.Select(builder.String).ToArray())))))),
            ("resources", builder.Array(rows)),
            ("lastOutcome", builder.String(presentation.LastOutcome)),
            ("messages", builder.Array(presentation.Messages.Select(builder.String).ToArray())),
            ("breath", frame.Breath is not { } breath ? builder.Null() : builder.Object(
                ("current", builder.Number(breath.Current)), ("maximum", builder.Number(breath.Maximum)),
                ("low", builder.Boolean(breath.Low)))),
            // The mode is the product's, and the session is the one place that is told it, so the
            // projection that the thin UI renders carries it rather than the UI keeping one.
            ("mode", builder.String(Mode(mode))),
            // The HUD names where the player is from the site the session projects, not from a label
            // the DOM carries, so every site a bundle starts at or moves to names itself.
            ("site", siteName is null ? builder.Null() : builder.Object(("name", builder.String(siteName)))),
            // The date and time the world's one calendar reads, named by the ruleset.
            ("calendar", calendar is not { } date ? builder.Null() : builder.Object(
                ("dayName", builder.String(date.DayName)), ("day", builder.Number(date.Day + 1)),
                ("monthName", builder.String(date.MonthName)), ("year", builder.Number(date.Year)),
                ("hour", builder.Number(date.Hour)), ("minute", builder.Number(date.Minute)),
                ("date", builder.String(date.DescribeDate())), ("time", builder.String(date.DescribeTime())))),
            // The compass reads the same authoritative yaw the camera does, with the ruleset's word for it.
            ("view", builder.Object(
                ("yawRadians", builder.Number(controls.YawRadians)),
                ("interaction", builder.String(mode == ProductMode.Modal ? "modal" : mode == ProductMode.Playing ? "aiming" : "held")),
                ("heading", builder.String(DaggerfallCompass.Word(controls.YawRadians))))),
            ("radial", builder.Array(frame.Radial.Select(command => builder.Object(("id", builder.String(command.Id)),
                ("label", builder.String(command.Label)), ("available", builder.Boolean(command.Available)),
                ("reason", command.Reason is { } reason ? builder.String(reason) : builder.Null()))).ToArray())),
            ("weapon", frame.Weapon is not { } weapon ? builder.Null() : builder.Object(
                ("drawn", builder.Boolean(weapon.Drawn)), ("name", builder.String(weapon.Name)),
                ("state", builder.String(DaggerfallHudText.WeaponState(weapon))))),
            ("inputDevice", builder.String(frame.InputDevice)),
            ("readout", frame.Readout is not { } readout ? builder.Null() : builder.Object(
                ("state", builder.String(readout.State)),
                ("refusal", readout.Refusal is { } refusal ? builder.String(refusal) : builder.Null()))),
            ("prompt", frame.Prompt is not { } prompt ? builder.Null() : builder.Object(
                ("action", builder.String(prompt.Action)), ("target", builder.String(prompt.Target)),
                ("detail", prompt.Detail is { } detail ? builder.String(detail) : builder.Null()))),
            // Status rows come from the owners that publish them rather than from this projection
            // guessing what an effect, an escort or a quest wants to say.
            ("slots", builder.Array(slots.Read().Select(slot => builder.Object(
                ("owner", builder.String(slot.Owner)),
                ("id", builder.String(slot.Id)),
                ("label", builder.String(slot.Label)),
                ("detail", builder.String(slot.Detail)),
                ("order", builder.Number(slot.Order)))).ToArray())),
            // Active effects are a structured list from the effects owner, not status sentences.
            ("effects", builder.Array((effects ?? []).Select(effect => builder.Object(
                ("id", builder.String(effect.Id)), ("name", builder.String(effect.Name)), ("spell", builder.String(effect.Spell)),
                ("source", effect.Source is null ? builder.Null() : builder.String(effect.Source)),
                ("remainingSeconds", effect.RemainingSeconds is long seconds ? builder.Number(seconds) : builder.Null()),
                ("remaining", builder.String(effect.Remaining)), ("detail", builder.String(effect.Detail)))).ToArray())),
            // A pad has no pointer and the DOM, not the product, owns whether a panel is open, so a
            // button that opens one asks for the DOM's own menu action. Publishing it with a revision
            // lets the DOM act on each request exactly once while the request itself stays visible.
            ("panelRequest", panelRequest is null
                ? builder.Null()
                : builder.Object(
                    ("panel", builder.String(panelRequest.Panel)),
                    ("revision", builder.String(panelRequest.Revision.ToString(CultureInfo.InvariantCulture))))),
            // A playing cinematic offers the one control its owner supports: skipping it.
            ("cinematic", cinematicSource is null ? builder.Null() : builder.Object(
                ("source", builder.String(cinematicSource)), ("skipLabel", builder.String("Skip")))),
            // The games the entry screen offers, while a new game can still choose one; absent otherwise.
            // Quit, where the product can quit: whether the game in progress has been played since it was kept.
            ("quit", frame.Quit is { } quit ? builder.Object(("unsaved", builder.Boolean(quit.Unsaved))) : builder.Null()),
            ("bundles", bundles is null ? builder.Null() : builder.Object(
                ("current", builder.String(bundles.Current.Value)),
                ("options", builder.Array(bundles.Options.Select(option => builder.Object(
                    ("id", builder.String(option.Id.Value)), ("title", builder.String(option.Title)))).ToArray())))),
            ("saveSlots", builder.Object(
                ("entries", builder.Array((saveSlots ?? []).Select(slot => builder.Object(
                    ("key", builder.String(slot.Key)),
                    ("label", builder.String(slot.Label)),
                    ("savedAtUtc", builder.String(slot.SavedAtUtc.ToString("O", CultureInfo.InvariantCulture))),
                    // What the game was when saved, as the ruleset described it; absent for a slot written without it.
                    ("character", slot.Description?.Character is { } character ? builder.String(character) : builder.Null()),
                    ("level", slot.Description?.Level is int level ? builder.Number(level) : builder.Null()),
                    ("location", slot.Description?.Location is { } location ? builder.String(location) : builder.Null()),
                    ("worldTime", slot.Description?.WorldTime is { } worldTime ? builder.String(worldTime) : builder.Null()),
                    ("playSeconds", slot.Description is { } described ? builder.Number(described.PlaySeconds) : builder.Null()),
                    ("ruleset", builder.String(slot.Ruleset)))).ToArray())),
                ("diagnostic", saveSlotDiagnostic is null ? builder.Null() : builder.String(saveSlotDiagnostic)))),
        ];
        if (controlSettings is not null)
            fields = [.. fields, ("controls", Controls(builder, controlSettings, controlDiagnostic, RefreshedArt, controlSettings.ControllerButtons(PadActions)))];
        if (activation is not null) fields = [.. fields, ("activation", builder.Object(
            ("message", builder.String(activation.Message)),
            ("applied", builder.Boolean(activation.Applied)),
            ("dialogue", activation.Dialogue is null ? builder.Null() : Dialogue(builder, activation.Dialogue))))];
        if (quests is not null) fields = [.. fields, ("quests", Quests(builder, quests))];
        fields = [.. fields, ("help", builder.Array(Help.Select(page => HelpPage(builder, page)).ToArray()))];
        if (frame.TutorialOffer is { } offer)
            fields = [.. fields, ("tutorial", builder.Object(("offer", builder.String(offer)), ("running", builder.Boolean(frame.TutorialRunning)),
                ("page", frame.Tutorial is { } shown ? builder.Object(("index", builder.Number(shown.Index)), ("count", builder.Number(shown.Count)),
                    ("content", HelpPage(builder, shown.Page))) : builder.Null())))];
        if (notebook is not null) fields = [.. fields, ("notebook", Notebook(builder, notebook))];
        fields = [.. fields, ("socialJournal", frame.SocialJournal is not { } socialJournal ? builder.Null() : builder.Object(
            ("households", builder.Array(socialJournal.Households.Select(entry => builder.Object(
                ("name", builder.String(entry.Name)),
                ("tier", builder.String(entry.Tier)),
                ("standing", builder.String(entry.Standing)),
                ("status", builder.String(entry.Status)),
                ("isFeud", builder.Boolean(entry.IsFeud)),
                ("settlementHint", entry.SettlementHint is { } hint ? builder.String(hint) : builder.Null()))).ToArray())),
            ("vouches", builder.Array(socialJournal.Vouches.Select(entry => builder.Object(
                ("targetName", builder.String(entry.TargetName)),
                ("voucherName", builder.String(entry.VoucherName)),
                ("kind", builder.String(entry.Kind)),
                ("status", builder.String(entry.Status)))).ToArray())),
            ("factions", builder.Array(socialJournal.Factions.Select(entry => builder.Object(
                ("name", builder.String(entry.Name)),
                ("standing", builder.String(entry.Standing)),
                ("detail", builder.String(entry.Detail)))).ToArray()))))];
        fields = [.. fields, ("speechBubbles", builder.Array((frame.SpeechBubbles ?? []).Select(bubble => builder.Object(
            ("actorId", builder.Number(bubble.ActorId)),
            ("speakerName", builder.String(bubble.SpeakerName)),
            ("kind", builder.String(bubble.Kind)),
            ("text", builder.String(bubble.Text)),
            ("screenX", builder.Number(bubble.ScreenX)),
            ("screenY", builder.Number(bubble.ScreenY)),
            ("opacity", builder.Number(bubble.Opacity)),
            ("offscreen", builder.String(bubble.Offscreen)),
            ("distanceMeters", builder.Number(bubble.DistanceMeters)))).ToArray()))];
        if (frame.CreateItem is { } createItem) fields = [.. fields, ("createItem", builder.Object(("revision", builder.String(createItem.Revision)),
            ("options", builder.Array(createItem.Options.Select(option => builder.Object(("id", builder.String(option.Id)), ("label", builder.String(option.Label)))).ToArray()))))];
        if (frame.Teleport is { } teleport) fields = [.. fields, ("teleport", builder.Object(("revision", builder.String(teleport.Revision)),
            ("options", builder.Array(teleport.Options.Select(option => builder.Object(("id", builder.String(option.Id)),
                ("label", builder.String(option.Label)), ("available", builder.Boolean(option.Available)))).ToArray()))))];
        if (frame.Property is { } property) fields = [.. fields, ("property", Property(builder, property))];
        if (transport is not null) fields = [.. fields, ("transport", Transport(builder, transport))];
        fields = [.. fields, ("dungeonText", dungeonText is null ? builder.Null() : builder.Object(
            ("actionId", builder.String(dungeonText.ActionId)),
            ("kind", builder.String(dungeonText.Kind.ToString())),
            ("text", builder.String(dungeonText.Text)),
            ("revision", builder.String(dungeonText.Revision.ToString(CultureInfo.InvariantCulture))),
            ("requiresAnswer", builder.Boolean(dungeonText.Kind == DaggerfallDungeonTextActionKind.ShowTextWithInput))))];
        fields = [.. fields, ("noticeBoard", frame.NoticeBoard is not { } noticeBoard ? builder.Null() : builder.Object(
            ("revision", builder.String(noticeBoard.Revision)),
            ("title", builder.String(noticeBoard.Title)),
            ("townName", builder.String(noticeBoard.TownName)),
            ("regionName", builder.String(noticeBoard.RegionName)),
            ("authorityName", noticeBoard.AuthorityName is { } authority ? builder.String(authority) : builder.Null()),
            ("status", noticeBoard.Status is { } status ? builder.String(status) : builder.Null()),
            ("entries", builder.Array(noticeBoard.Entries.Select(entry => builder.Object(
                ("id", builder.String(entry.Id)),
                ("kind", builder.String(entry.Kind)),
                ("kindLabel", builder.String(entry.KindLabel)),
                ("heading", builder.String(entry.Heading)),
                ("body", builder.String(entry.Body)),
                ("lead", entry.Lead is not { } lead ? builder.Null() : builder.Object(
                    ("kind", builder.String(lead.Kind)),
                    ("actionLabel", builder.String(lead.ActionLabel)),
                    ("pickedUp", builder.Boolean(lead.PickedUp)),
                    ("targetSummary", lead.TargetSummary is { } target ? builder.String(target) : builder.Null()),
                    ("rewardGold", lead.RewardGold is int gold ? builder.Number(gold) : builder.Null()))))).ToArray()))))];
        fields = [.. fields, ("death", death is null ? builder.Null() : Death(builder, death))];
        fields = [.. fields, ("rest", rest is null ? builder.Null() : Rest(builder, rest))];
        fields = [.. fields, ("lodging", lodging is null ? builder.Null() : builder.Object(
            ("key", builder.String(lodging.Key)), ("name", builder.String(lodging.Name)),
            ("days", builder.Number(lodging.Days)), ("price", builder.Number(lodging.Price)),
            ("remainingHours", builder.Number(lodging.RemainingHours)), ("canBook", builder.Boolean(lodging.CanBook)),
            ("maximumDays", builder.Number(DaggerfallLodgingState.MaximumDays))))];
        fields = [.. fields, ("map", map is null ? builder.Null() : DaggerfallMapProjection.Wire(builder, map)),
            ("mapAbsence", frame.MapAbsence is { } absence ? builder.String(absence) : builder.Null())];
        fields = [.. fields, ("expedition", expedition is null ? builder.Null() : Expedition(builder, expedition)),
            ("worldMap", frame.WorldMap is { } world ? WorldMap(builder, world) : builder.Null())];
        if (inventory is not null) fields = [.. fields, ("inventory", Inventory(builder, inventory))];
        // Contents are an affordance the same way focus is: a dead or paused product refuses the take
        // its gate would otherwise honour, so the panel is published only in the mode that lets the
        // interaction act rather than offering buttons that silently do nothing.
        fields = [.. fields, ("loot", loot is null || mode != ProductMode.Modal ? builder.Null() : Loot(builder, loot))];
        if (character is not null) fields = [.. fields, ("character", Character(builder, character, mode == ProductMode.Title && frame.CharacterCreationAvailable, mode == ProductMode.Playing))];
        if (compositionIdentity is not null)
            fields = [.. fields, ("composition", Composition(builder, compositionIdentity))];
        if (uiArt is not null)
        {
            // The revision is cheap and always present, so the DOM can tell whether the copy it holds
            // is the one this session shows.
            fields = [.. fields, ("uiArtRevision", builder.String(uiArt.Revision)), ("pickScreens", builder.Array(uiArt.PickScreens.Select(builder.String).ToArray())),
                ("screens", builder.Object(frame.Screens.OrderBy(screen => screen.Key, StringComparer.Ordinal)
                    .Select(screen => (screen.Key, builder.String(screen.Value))).ToArray())),
                // The game's name, which the page sets over a title painting that carries no lettering of its own.
                ("gameName", builder.String(DaggerfallHudText.GameName))];
            if (_artPending)
            {
                fields = [.. fields, ("uiArt", Art(builder, uiArt))];
                _artPending = false;
                _demandedPending = true;
            }

            // Art a projection draws from a catalog too large to send whole - the paper doll's worn items -
            // is read when first drawn and travels as its own small block, again only when it grew or the
            // DOM asked for it by the revision it lacks.
            if (character?.PaperDoll is { } doll) uiArt.Demand(doll.MediaIds);
            uiArt.Demand(frame.Screens.Values);
            uiArt.DemandTitleScene(frame.Screens.Values);
            // The portraits a screen names: the sheet's, creation's faces and escorts', each refreshed where it has art.
            uiArt.Demand([.. character?.Identity?.SelectedMedia?.Select(media => media.MediaId) ?? [],
                .. character?.Creation?.Faces.Select(face => face.MediaId) ?? [], .. quests?.EscortFaces.Select(face => face.MediaId) ?? []]);
            // So are the item icons: a worn item's is its paper-doll image, another template's its own.
            uiArt.Demand(IconArt([.. inventory?.Items ?? [], .. loot?.Items ?? []],
                activation?.Dialogue?.Merchant is { } merchant ? [.. merchant.Stock, .. merchant.PlayerItems] : []));
            fields = [.. fields, ("uiArtDemandedRevision", builder.String(uiArt.DemandedRevision))];
            if (_demandedPending || uiArt.Demanded.Count != _demandedSent)
            {
                // A DOM that holds the block as far as the last send takes only what was demanded since, so a growing
                // block - the atlas's tiles among it - never travels whole again; one that asked for it by revision, or
                // that holds a different count, takes it whole.
                int from = _demandedPending ? 0 : _demandedSent;
                fields = [.. fields, ("uiArtDemanded", builder.Object(("revision", builder.String(uiArt.DemandedRevision)), ("from", builder.Number(from)),
                    ("images", builder.Array(uiArt.Demanded.Skip(from).Select(image => ArtImage(builder, image)).ToArray()))))];
                _demandedSent = uiArt.Demanded.Count;
                _demandedPending = false;
            }
        }

        uint root = builder.Object(fields);
        (_publisher ??= new UiProjectionPublisher(ui, _hud)).Publish(builder, root);
    }

    /// <summary>
    /// The open travel map. Positions are world-map pixels and each image states the world rectangle it
    /// draws, so the DOM places a dot or a region name by proportion and decides nothing about travel.
    /// </summary>
    private uint TravelMap(UiValueBuilder builder, DaggerfallTravelMapView map)
    {
        uint Image(DaggerfallTravelMapImage image) => builder.Object(
            ("image", builder.String(image.MediaId)),
            ("width", builder.Number(image.Width)), ("height", builder.Number(image.Height)),
            ("left", builder.Number(image.Left)), ("top", builder.Number(image.Top)),
            ("right", builder.Number(image.Right)), ("bottom", builder.Number(image.Bottom)));
        // The atlas: the page asks for the tiles it shows (atlas-tiles), and draws each granted one from its URL.
        uint Atlas(DaggerfallAtlasTiles tiles) => builder.Object(("tileSize", builder.Number(tiles.Atlas.TileSize)),
            ("levels", builder.Array(tiles.Atlas.Levels.Select(level => builder.Object(("level", builder.Number(level.Level)),
                ("width", builder.Number(level.Width)), ("height", builder.Number(level.Height)),
                ("columns", builder.Number(level.Columns)), ("rows", builder.Number(level.Rows)))).ToArray())),
            ("tiles", builder.Array(tiles.Urls.Select(tile => builder.Object(("id", builder.String(tile.Id)), ("url", builder.String(tile.Url)))).ToArray())));
        // The places, and the legend that names their families, travel only when they changed or the page asked again.
        bool sendPlaces = map.PlacesRevision != _travelPlacesSent;
        _travelPlacesSent = map.PlacesRevision;
        (string, uint)[] places = !sendPlaces ? [] : [
            ("places", builder.Array(map.Places.Select(place => builder.Object(
                ("region", builder.Number(place.Id.Region)),
                ("index", builder.Number(place.Id.Index)),
                ("name", builder.String(place.Name)),
                ("kind", builder.String(DaggerfallSiteKinds.Label(place.Kind))),
                ("category", builder.String(DaggerfallSiteKinds.MapCategory(place.Kind))),
                ("tier", builder.Number(DaggerfallSiteKinds.MapTier(place.Kind))),
                ("x", builder.Number(place.MapPixel.X)),
                ("y", builder.Number(place.MapPixel.Y)))).ToArray())),
            ("legend", builder.Array(map.Places.Select(place => DaggerfallSiteKinds.MapCategory(place.Kind)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(category => builder.Object(
                    ("category", builder.String(category)),
                    ("label", builder.String(DaggerfallSiteKinds.MapCategoryLabel(category))))).ToArray()))];
        return builder.Object([
            ("worldWidth", builder.Number(DaggerfallTravelMapPixel.Width)), ("worldHeight", builder.Number(DaggerfallTravelMapPixel.Height)),
            ("atlas", map.Base.Atlas is { } atlas ? Atlas(atlas) : builder.Null()),
            // The classic map: the world image, and each region's sheet at the rectangle it draws.
            ("classic", map.Base.Atlas is not null ? builder.Null() : builder.Object(("world", Image(map.Base.ClassicWorld)),
                ("sheets", builder.Array(map.Base.ClassicSheets.Select(sheet => builder.Object(
                    ("region", builder.Number(sheet.Region)), ("art", Image(sheet.Image)))).ToArray())))),
            ("player", map.Player is not { } player ? builder.Null() : builder.Object(
                ("x", builder.Number(player.X)), ("y", builder.Number(player.Y)),
                ("heading", map.Heading is { } heading ? builder.Number(heading) : builder.Null()))),
            ("regions", builder.Array(map.Regions.Select(region => builder.Object(
                ("region", builder.Number(region.Region)),
                ("name", builder.String(region.Name)),
                ("x", builder.Number(region.X)), ("y", builder.Number(region.Y)),
                ("discovered", builder.Number(region.Discovered)))).ToArray())),
            ("placesRevision", builder.String(map.PlacesRevision)),
            .. places,
            // The names of the land and sea, from the game's one list of them, each written from its kind's zoom.
            ("names", builder.Array(map.Names.Names.Select(name => builder.Object(
                ("id", builder.String(name.Id)), ("name", builder.String(name.Name)), ("kind", builder.String(name.Kind)),
                ("shownFrom", builder.String(map.Names.KindOf(name).ShownFrom.ToString().ToLowerInvariant())),
                ("x", builder.Number(name.X)), ("y", builder.Number(name.Y)))).ToArray()))]);
    }

    private string? _travelPlacesSent;

    /// <summary>Sends the travel map's places and the realms' shapes on the next snapshot, because the page opened the map or lost them.</summary>
    internal void RequestTravelPlaces() { _travelPlacesSent = null; _realmOutlinesSent = false; }

    private static uint Mark(UiValueBuilder builder, DaggerfallExpeditionMark? mark, string? name) => mark is null ? builder.Null() : builder.Object(
        ("x", builder.Number(mark.Pixel.X)), ("y", builder.Number(mark.Pixel.Y)),
        ("name", name is null ? builder.Null() : builder.String(name)));

    private static uint Found(UiValueBuilder builder, IReadOnlyList<DaggerfallTravelDestination> found) => builder.Array(found.Select(place => builder.Object(
        ("region", builder.Number(place.Id.Region)), ("index", builder.Number(place.Id.Index)),
        ("name", builder.String(place.Name)), ("kind", builder.String(DaggerfallSiteKinds.Label(place.Kind))),
        ("x", builder.Number(place.MapPixel.X)), ("y", builder.Number(place.MapPixel.Y)))).ToArray());

    /// <summary>
    /// The world map: the atlas with where the party or the player stands, where the party heads, the pin and the last
    /// Find, in world-map pixels; whether the party is out, and whether Travel there can set it going.
    /// </summary>
    private uint WorldMap(UiValueBuilder builder, DaggerfallWorldMapView view) => builder.Object(
        ("map", TravelMap(builder, view.Map)),
        ("party", builder.Object(("x", builder.Number(view.PartyX)), ("y", builder.Number(view.PartyY)))),
        ("destination", Mark(builder, view.Destination, view.DestinationName)),
        ("pin", Mark(builder, view.Pin, view.PinName)),
        ("found", Found(builder, view.Found)),
        ("travelling", builder.Boolean(view.Travelling)),
        ("canTravel", builder.Boolean(view.CanTravel)),
        ("realms", view.Realms is { } realms ? Realms(builder, realms) : builder.Null()));

    /// <summary>
    /// The Realms view (#11144): each board region's shade, and the key, every snapshot; the regions' shapes travel with
    /// the map's places, only when the page opened the map or lost them.
    /// </summary>
    private uint Realms(UiValueBuilder builder, DaggerfallRealmsView realms)
    {
        (string, uint)[] outlines = _realmOutlinesSent ? [] : [("outlines", builder.Array(realms.Outlines.Select(outline => builder.Object(
            ("region", builder.Number(outline.Region)), ("path", builder.String(outline.Path)))).ToArray()))];
        _realmOutlinesSent = true;
        return builder.Object([
            ("regions", builder.Array(realms.Regions.Select(region => builder.Object(
                ("region", builder.Number(region.Region)), ("arms", builder.String(region.Arms)),
                ("colour", builder.String(region.Colour)), ("liege", builder.Boolean(region.Liege)))).ToArray())),
            ("key", builder.Array(realms.Key.Select(line => builder.Object(
                ("arms", builder.String(line.Arms)), ("name", builder.String(line.Name)),
                ("blazon", builder.String(line.Blazon)), ("colour", builder.String(line.Colour)))).ToArray())),
            .. outlines]);
    }

    private bool _realmOutlinesSent;

    /// <summary>
    /// The expedition's travel map: the names over the world the Engine draws, each where the view puts it (across and
    /// down its view, 0 to 1), the way the view faces and whether it follows the party, and the panels about it. Positions
    /// are world-map pixels (the party's between two of them as it walks); labels and refusals are the ruleset's words.
    /// Only the bands within the party's sight are sent.
    /// </summary>
    private static uint Expedition(UiValueBuilder builder, DaggerfallExpeditionView view)
    {
        uint Mark(DaggerfallExpeditionMark? mark, string? name) => DaggerfallHudProjection.Mark(builder, mark, name);
        uint Vital(DaggerfallExpeditionVital vital) => builder.Object(
            ("current", builder.Number(vital.Current)), ("maximum", builder.Number(vital.Maximum)));
        return builder.Object(
            ("labels", builder.Array(view.Labels.Select(label => label.Opacity < .995
                ? builder.Object(
                    ("name", builder.String(label.Name)), ("kind", builder.String(label.Kind)),
                    ("across", builder.Number(label.Across)), ("down", builder.Number(label.Down)),
                    ("opacity", builder.Number(Math.Round(label.Opacity, 2))))
                : builder.Object(
                    ("name", builder.String(label.Name)), ("kind", builder.String(label.Kind)),
                    ("across", builder.Number(label.Across)), ("down", builder.Number(label.Down)))).ToArray())),
            ("view", builder.Object(("heading", builder.Number(view.ViewHeading)), ("following", builder.Boolean(view.Following)))),
            ("destination", Mark(view.Destination, view.DestinationName)),
            ("pin", Mark(view.Pin, view.PinName)),
            ("mode", builder.String(view.Mode.ToString().ToLowerInvariant())),
            ("speed", builder.Number(view.Speed)),
            ("speeds", builder.Number(view.Speeds)),
            ("ship", builder.String(view.Ship.ToString().ToLowerInvariant())),
            ("swimming", builder.Boolean(view.Swimming)),
            ("canBoard", builder.Boolean(view.CanBoard)),
            ("shipFare", builder.Number(view.ShipFare)),
            ("date", builder.String(view.Date)),
            ("time", builder.String(view.Time)),
            ("weather", builder.String(view.Weather.ToString().ToLowerInvariant())),
            ("land", builder.String(view.Land)),
            ("here", view.Here is null ? builder.Null() : builder.String(view.Here)),
            ("lodging", view.Lodging is int lodging ? builder.Number(lodging) : builder.Null()),
            ("remaining", view.RemainingSeconds is long remaining ? builder.String(DaggerfallCalendar.DescribeDuration(remaining)) : builder.Null()),
            ("transport", builder.String(view.Transport.ToString().ToLowerInvariant())),
            ("health", Vital(view.Health)), ("fatigue", Vital(view.Fatigue)), ("magicka", Vital(view.Magicka)),
            ("canLeave", builder.Boolean(view.CanLeave)),
            ("canEnter", builder.Boolean(view.CanEnter)),
            ("enterLabel", builder.String(view.EnterLabel)),
            ("encounter", view.Encounter is not { } encounter ? builder.Null()
                : builder.Object(("title", builder.String(encounter.Title)), ("line", builder.String(encounter.Line)))),
            ("teleport", builder.Boolean(view.Teleporting)),
            ("teleportPlace", view.TeleportPlace is null ? builder.Null() : builder.String(view.TeleportPlace)),
            ("message", view.Message is null ? builder.Null() : builder.String(view.Message)),
            ("found", Found(builder, view.Found)),
            ("convoySides", builder.Array(view.ConvoySides.Select(side => builder.String(side)).ToArray())),
            ("convoyRide", view.ConvoyRide is null ? builder.Null() : builder.String(view.ConvoyRide)),
            ("canLeaveConvoy", builder.Boolean(view.CanLeaveConvoy)),
            ("bands", builder.Array(view.Bands.Select(band => builder.Object(
                ("id", builder.Number(band.Id)),
                ("name", builder.String(band.Name)), ("kind", builder.String(band.Kind.ToString().ToLowerInvariant())),
                ("category", builder.String(band.Category)),
                ("faction", band.Faction is null ? builder.Null() : builder.String(band.Faction)),
                ("banner", band.Banner is null ? builder.Null() : builder.String(band.Banner)),
                ("clashSides", band.ClashSides is null ? builder.Null() : builder.String(band.ClashSides)),
                ("origin", band.OriginName is null ? builder.Null() : builder.String(band.OriginName)),
                ("destination", band.DestinationName is null ? builder.Null() : builder.String(band.DestinationName)),
                ("detail", band.Detail is null ? builder.Null() : builder.String(band.Detail)),
                ("isClash", builder.Boolean(band.IsClash)),
                ("hostile", builder.Boolean(band.Hostile)),
                ("x", builder.Number(band.X)), ("y", builder.Number(band.Y)),
                ("camp", builder.Boolean(band.Camp)), ("spotted", builder.Boolean(band.Spotted)))).ToArray())));
    }

    private static uint Property(UiValueBuilder builder, DaggerfallPropertyView property) => builder.Object(
        ("bankAvailable", builder.Boolean(property.BankAvailable)),
        ("offers", builder.Array(property.Offers.Select(offer => builder.Object(
            ("key", builder.String(offer.Key)), ("name", builder.String(offer.Name)),
            ("price", builder.String(offer.Price)), ("salePrice", builder.String(offer.SalePrice)),
            ("owned", builder.Boolean(offer.Owned)), ("canBuy", builder.Boolean(offer.CanBuy)),
            ("canSell", builder.Boolean(offer.CanSell)), ("canEnter", builder.Boolean(offer.CanEnter)),
            ("enterable", builder.Boolean(offer.Enterable)))).ToArray())),
        ("storage", property.Storage is not { } storage ? builder.Null() : builder.Object(
            ("key", builder.String(storage.Key)), ("revision", builder.String(storage.Revision)),
            ("items", builder.Array(storage.Items.Select(item => Item(builder, item)).ToArray())),
            ("storeRefusals", builder.Array(storage.StoreRefusals.Select(refusal => builder.Object(
                ("item", builder.String(refusal.Item)), ("reason", builder.String(refusal.Reason)))).ToArray())))));

    private static uint Transport(UiValueBuilder builder, DaggerfallTransportPresentation transport) => builder.Object(
        ("mode", builder.String(transport.Mode.ToString().ToLowerInvariant())),
        ("onShip", builder.Boolean(transport.OnShip)),
        ("canRun", builder.Boolean(transport.CanRun)),
        ("summary", builder.String(transport.Summary)),
        ("travelModifier", builder.Number(transport.TravelModifier)),
        ("oceanMinutesPerMapPixel", builder.Number(transport.OceanMinutesPerMapPixel)),
        ("options", builder.Array(transport.Options.Select(option => builder.Object(
            ("id", builder.String(option.Id)),
            ("mode", builder.String(option.Mode.ToString().ToLowerInvariant())),
            ("available", builder.Boolean(option.Available)),
            ("selected", builder.Boolean(option.Selected)),
            ("label", builder.String(option.Label)),
            ("message", builder.String(option.Message)),
            ("travelModifier", builder.Number(option.TravelModifier)))).ToArray())),
        ("wagon", builder.Object(
            ("exists", builder.Boolean(transport.Wagon.Exists)),
            ("accessible", builder.Boolean(transport.Wagon.Accessible)),
            ("id", transport.Wagon.Id is long wagonId ? builder.Number(wagonId) : builder.Null()),
            ("usedKilograms", builder.Number(transport.Wagon.UsedClassicUnits / (double)DaggerfallEncumbrance.ClassicUnitsPerKilogram)),
            ("capacityKilograms", builder.Number(transport.Wagon.CapacityClassicUnits / (double)DaggerfallEncumbrance.ClassicUnitsPerKilogram)),
            ("storeRevision", transport.Wagon.StoreRevision is ulong revision
                ? builder.String(revision.ToString(CultureInfo.InvariantCulture)) : builder.Null()),
                ("message", builder.String(transport.Wagon.Message)),
                ("items", builder.Array(transport.Wagon.Items.Select(item => builder.Object(
                    ("key", builder.String(item.Key)),
                    ("definition", builder.String(item.Definition)),
                    ("label", builder.String(item.Label)),
                    ("quantity", builder.String(item.Quantity)))).ToArray())),
                ("refusedDefinitions", builder.Array(transport.Wagon.RefusedDefinitions.Select(builder.String).ToArray())))));

    /// <summary>
    /// The control and video preferences the settings page edits. Every fractional value goes out as the decimal its float
    /// was written as (0.1, not the widened 0.10000000149), so a range row's step divides its span: arrows reach the
    /// maximum and a typed value on the step is accepted (#11003).
    /// </summary>
    internal static uint Controls(UiValueBuilder builder, DaggerfallControlSettings settings, string? diagnostic, bool refreshedArt,
        IReadOnlyDictionary<string, IReadOnlyList<int>> controllerButtons) => builder.Object(
        ("diagnostic", builder.String(diagnostic ?? "")),
        ("lookSensitivity", Setting(builder, settings.LookSensitivity)),
        ("invertVertical", builder.Boolean(settings.InvertVertical)),
        ("uiScale", settings.UiScale is float uiScale ? Setting(builder, uiScale) : builder.Null()),
        ("modesty", builder.Boolean(settings.Modesty)),
        ("cameraMotion", Setting(builder, settings.CameraMotion)),
        ("cameraMotionStep", Setting(builder, DaggerfallControlSettings.CameraMotionStep)),
        // Ground cover grows only from a refreshed art set, so it is offered only with one.
        ("groundCover", refreshedArt ? builder.Object(
            ("grows", builder.Boolean(settings.GroundCover)),
            ("distance", Setting(builder, settings.ClutterDistance)),
            ("minimum", Setting(builder, DaggerfallControlSettings.MinimumClutterDistance)),
            ("maximum", Setting(builder, DaggerfallControlSettings.MaximumClutterDistance)),
            ("step", Setting(builder, DaggerfallControlSettings.ClutterDistanceStep))) : builder.Null()),
        // Which lamps cast shadows near the player, in sectors of what share of the game's side (0 for none), and outdoors.
        ("lampShadows", builder.Object(
            ("lamps", builder.String(settings.LampShadows.Lamps.ToString().ToLowerInvariant())),
            ("lampChoices", builder.Array(Enum.GetValues<DaggerfallLampShadowLamps>().Select(lamps => builder.Object(
                ("id", builder.String(lamps.ToString().ToLowerInvariant())), ("label", builder.String(DaggerfallLampShadowChoice.Label(lamps))))).ToArray())),
            ("sectors", Setting(builder, settings.LampShadows.SectorShare)),
            ("outdoors", builder.Boolean(settings.LampShadows.Outdoors)),
            ("sectorShares", builder.Array(DaggerfallLampShadowChoice.SectorShares.Select(share => Setting(builder, share)).ToArray())))),
        // Building relief draws only with a refreshed art set, so its outward toggle, strength and reach are offered only with one.
        ("surfaceRelief", refreshedArt ? builder.Object(
            ("extrude", builder.Boolean(settings.ExteriorExtrude)),
            ("strength", Setting(builder, settings.SurfaceRelief)),
            ("maximum", Setting(builder, DaggerfallControlSettings.MaximumSurfaceRelief)),
            ("step", Setting(builder, DaggerfallControlSettings.SurfaceReliefStep)),
            ("distance", Setting(builder, settings.ReliefDistance)),
            ("distanceMinimum", Setting(builder, DaggerfallControlSettings.MinimumReliefDistance)),
            ("distanceMaximum", Setting(builder, DaggerfallControlSettings.MaximumReliefDistance)),
            ("distanceStep", Setting(builder, DaggerfallControlSettings.ReliefDistanceStep))) : builder.Null()),
        // Outward interior silhouette relief runs on classic and refreshed interior/dungeon surfaces alike.
        ("interiorExtrude", builder.Object(
            ("enabled", builder.Boolean(settings.InteriorExtrude)),
            ("depth", Setting(builder, settings.InteriorExtrudeDepth)),
            ("depthMinimum", Setting(builder, DaggerfallControlSettings.MinimumInteriorExtrudeDepth)),
            ("depthMaximum", Setting(builder, DaggerfallControlSettings.MaximumInteriorExtrudeDepth)),
            ("depthStep", Setting(builder, DaggerfallControlSettings.InteriorExtrudeDepthStep)),
            ("cutoff", Setting(builder, settings.InteriorExtrudeCutoff)),
            ("cutoffMinimum", Setting(builder, DaggerfallControlSettings.MinimumInteriorExtrudeCutoff)),
            ("cutoffMaximum", Setting(builder, DaggerfallControlSettings.MaximumInteriorExtrudeCutoff)),
            ("cutoffStep", Setting(builder, DaggerfallControlSettings.InteriorExtrudeCutoffStep)),
            ("distance", Setting(builder, settings.InteriorExtrudeDistance)),
            ("distanceMinimum", Setting(builder, DaggerfallControlSettings.MinimumInteriorExtrudeDistance)),
            ("distanceMaximum", Setting(builder, DaggerfallControlSettings.MaximumInteriorExtrudeDistance)),
            ("distanceStep", Setting(builder, DaggerfallControlSettings.InteriorExtrudeDistanceStep)))),
        ("uiScaleRange", builder.Object(
            ("minimum", Setting(builder, DaggerfallControlSettings.MinimumUiScale)),
            ("maximum", Setting(builder, DaggerfallControlSettings.MaximumUiScale)),
            ("step", Setting(builder, DaggerfallControlSettings.UiScaleStep)))),
        ("volumes", builder.Array(DaggerfallControlSettings.SoundBuses.Select(bus => builder.Object(
            ("id", builder.String(bus.Id)), ("label", builder.String(bus.Label)), ("level", Setting(builder, settings.Volume(bus.Id))))).ToArray())),
        ("volumeStep", Setting(builder, DaggerfallControlSettings.VolumeStep)),
        ("categories", builder.Array(DaggerfallControlSettings.Categories.Select(category => builder.Object(
            ("id", builder.String(category.Id)), ("label", builder.String(category.Label)))).ToArray())),
        ("bindings", builder.Array(DaggerfallControlSettings.Catalog.Select(action => builder.Object(
            ("id", builder.String(action.Id)), ("category", builder.String(action.Category)),
            ("label", builder.String(DaggerfallControlSettings.Labels[action.Id])),
            ("keys", builder.Array(settings.KeysFor(action.Id).Select(builder.String).ToArray())),
            ("fixed", builder.Boolean(DaggerfallControlSettings.FixedReason(action.Id) is not null)),
            ("fixedReason", DaggerfallControlSettings.FixedReason(action.Id) is { } reason ? builder.String(reason) : builder.Null()),
            ("buttons", builder.Array(controllerButtons[action.Id].Select(button => builder.Number(button)).ToArray())),
            ("buttonFixedReason", DaggerfallControlSettings.ButtonFixedReason(action.Id) is { } padReason ? builder.String(padReason) : builder.Null()))).ToArray())));

    /// <summary>A float preference as the shortest decimal that names it, which a float widened to double is not.</summary>
    private static uint Setting(UiValueBuilder builder, float value) => builder.Number((double)(decimal)value);

    internal static uint Dialogue(UiValueBuilder builder, DaggerfallDialogueView dialogue) => builder.Object(
        ("revision", builder.String(dialogue.Revision)),
        ("targetLabel", builder.String(dialogue.TargetLabel)),
        ("questContacts", builder.Array(dialogue.QuestContacts.Select(contact => builder.Object(
            ("instance", builder.String(contact.InstanceId)), ("symbol", builder.String(contact.Symbol)))).ToArray())),
        ("bankAvailable", builder.Boolean(dialogue.BankAvailable)),
        // The person screen's chooser: each service with its name, in order, and the page contact opens on.
        ("services", builder.Array(dialogue.Services.Select(service => builder.Object(
            ("id", builder.String(service.Id)), ("label", builder.String(service.Label)))).ToArray())),
        ("opensOn", builder.String(dialogue.OpensOn)),
        ("merchant", dialogue.Merchant is null ? builder.Null() : Merchant(builder, dialogue.Merchant)),
        ("retainer", dialogue.Retainer is null ? builder.Null() : Retainer(builder, dialogue.Retainer)),
        ("greeting", builder.String(dialogue.Greeting)),
        ("comprehendLanguagesBonus", builder.Number(dialogue.ComprehendLanguagesBonus)),
        ("tone", builder.String(dialogue.Tone)),
        // The tones a conversation can take, with their names, so the screen keeps no list of its own.
        ("tones", builder.Array(Enum.GetValues<DaggerfallDialogueTone>().Select(tone => builder.Object(
            ("id", builder.String(tone.ToString().ToLowerInvariant())), ("label", builder.String(tone.ToString())))).ToArray())),
        ("question", dialogue.Question is null ? builder.Null() : builder.String(dialogue.Question)),
        ("reply", dialogue.Reply is null ? builder.Null() : builder.String(dialogue.Reply)),
        ("topics", builder.Array(dialogue.Topics.Select(topic => builder.Object(
            ("id", builder.String(topic.Id)),
            ("label", builder.String(topic.Label)),
            ("key", topic.Key is null ? builder.Null() : builder.String(topic.Key)),
            ("group", builder.String(topic.Group)),
            ("category", topic.Category is null ? builder.Null() : builder.String(topic.Category)))).ToArray())),
        ("topicGroups", builder.Array(DaggerfallDialogueTopicGroups.All.Select(group => builder.Object(
            ("id", builder.String(group.Id)), ("label", builder.String(group.Label)))).ToArray())),
        ("tavern", dialogue.Tavern is not { } tavern ? builder.Null() : builder.Object(
            ("hungry", builder.Boolean(tavern.Hungry)),
            ("menu", builder.Array(tavern.Menu.Select(item => builder.Object(
                ("id", builder.String(item.Id)), ("label", builder.String(item.Label)), ("price", builder.Number(item.Price)))).ToArray())))),
        ("training", dialogue.Training is not { } training ? builder.Null() : builder.Object(
            ("providerFaction", builder.Number(training.ProviderFactionId)),
            ("membershipFaction", builder.Number(training.MembershipFactionId)),
            ("member", builder.Boolean(training.IsMember)),
            ("rank", builder.Number(training.Rank)),
            ("price", builder.Number(training.Price)),
            ("durationSeconds", builder.Number(training.DurationSeconds)),
            ("durationHours", builder.Number(Math.Max(1, (long)Math.Round(training.DurationSeconds / 3600d, MidpointRounding.AwayFromZero)))),
            ("cooldownReadySecond", builder.Number(training.CooldownReadySecond)),
            ("skills", builder.Array(training.Skills.Select(skill => builder.Object(
                ("id", builder.String(skill.Id)),
                ("label", builder.String(DaggerfallCharacterState.Label(skill.Id))),
                ("permanentValue", builder.Number(skill.PermanentValue)),
                ("maximumValue", builder.Number(skill.MaximumValue)),
                ("trainable", builder.Boolean(skill.Trainable)))).ToArray())))),
        ("diagnostics", builder.Array(dialogue.Diagnostics.Select(builder.String).ToArray())));

    private static uint ItemMakerSetting(UiValueBuilder builder, DaggerfallItemMakerSetting setting) => builder.Object(
        ("key", builder.String(setting.Key)), ("name", builder.String(setting.Name)), ("cost", builder.Number(setting.Cost)),
        ("forced", builder.Array(setting.Forced.Select(builder.String).ToArray())));

    private static uint Options(UiValueBuilder builder, IReadOnlyList<string> labels) =>
        builder.Array(labels.Select((label, value) => builder.Object(("value", builder.Number(value)), ("label", builder.String(label)))).ToArray());

    /// <summary>
    /// Where the spell icons are drawn from: the classic atlas, its row length and its icon count, and with refreshed
    /// art drawn, each cell's own replacement image (null where it has none).
    /// </summary>
    private static uint SpellIcons(UiValueBuilder builder, IReadOnlyList<string?>? images) => builder.Object(
        ("media", builder.String(DaggerfallSpellConstruction.IconAtlasMedia)),
        ("columns", builder.Number(DaggerfallSpellConstruction.IconAtlasColumns)),
        ("count", builder.Number(DaggerfallSpellConstruction.IconCount)),
        ("images", images is null ? builder.Null() : builder.Array(images.Select(image => image is null ? builder.Null() : builder.String(image)).ToArray())));

    /// <summary>
    /// Where the targeting and element tiles are drawn from: the classic atlas, its size, each tile's rect in it by
    /// range type and by element, and with refreshed art drawn, each tile's own replacement image and shape.
    /// </summary>
    private static uint SpellSelectors(UiValueBuilder builder, DaggerfallSpellArt? art)
    {
        uint Tiles(int x, int width, IReadOnlyList<DaggerfallSpellTile?>? tiles) => builder.Array([.. Enumerable.Range(0, DaggerfallSpellConstruction.SelectorCount)
            .Select(index => builder.Object(("x", builder.Number(x)), ("y", builder.Number(index * DaggerfallSpellConstruction.SelectorHeight)),
                ("width", builder.Number(width)), ("height", builder.Number(DaggerfallSpellConstruction.SelectorHeight)),
                ("image", tiles?[index] is { } tile ? builder.String(tile.Image) : builder.Null()),
                ("aspect", tiles?[index] is { } shaped ? builder.Number(shaped.Aspect) : builder.Null())))]);
        return builder.Object(("media", builder.String(DaggerfallSpellConstruction.SelectorAtlasMedia)),
            ("width", builder.Number(DaggerfallSpellConstruction.TargetTileWidth + DaggerfallSpellConstruction.ElementTileWidth)),
            ("height", builder.Number(DaggerfallSpellConstruction.SelectorCount * DaggerfallSpellConstruction.SelectorHeight)),
            ("targets", Tiles(0, DaggerfallSpellConstruction.TargetTileWidth, art?.Targets)),
            ("elements", Tiles(DaggerfallSpellConstruction.TargetTileWidth, DaggerfallSpellConstruction.ElementTileWidth, art?.Elements)));
    }

    internal static uint SpellMaker(UiValueBuilder builder, DaggerfallSpellMakerView maker, DaggerfallSpellArt? art) => builder.Object(
        ("revision", builder.String(maker.Revision)), ("provider", builder.String(maker.Provider)),
        ("icons", SpellIcons(builder, art?.Icons)),
        ("selectors", SpellSelectors(builder, art)),
        ("limits", builder.Object(("nameLength", builder.Number(DaggerfallSpellConstruction.MaximumNameLength)),
            ("icons", builder.Number(DaggerfallSpellConstruction.IconCount)), ("effects", builder.Number(DaggerfallSpellConstruction.MaximumEffects)),
            ("duration", builder.Number(DaggerfallSpellConstruction.MaximumDuration)), ("chance", builder.Number(DaggerfallSpellConstruction.MaximumChance)),
            ("magnitude", builder.Number(DaggerfallSpellConstruction.MaximumMagnitude)), ("perLevels", builder.Number(DaggerfallSpellConstruction.MaximumPerLevels)))),
        ("targets", Options(builder, Policies.DaggerfallMagicCostPolicy.TargetLabels)),
        ("elements", Options(builder, Policies.DaggerfallMagicCostPolicy.ElementLabels)),
        ("effects", builder.Array(maker.Effects.Select(effect => builder.Object(("key", builder.String(effect.Key)),
            ("name", builder.String(DaggerfallEffectCatalog.Label(effect.Key))), ("school", builder.String(effect.School)),
            ("type", builder.Number(effect.Type)), ("subType", builder.Number(effect.SubType)),
            ("duration", builder.Boolean(effect.Duration)), ("chance", builder.Boolean(effect.Chance)), ("magnitude", builder.Boolean(effect.Magnitude)),
            ("targets", builder.Number(effect.Targets)), ("elements", builder.Number(effect.Elements)))).ToArray())),
        ("draft", builder.Object(("name", builder.String(maker.Draft.Name)), ("element", builder.Number(maker.Draft.Element)),
            ("rangeType", builder.Number(maker.Draft.RangeType)), ("icon", builder.Number(maker.Draft.Icon)),
            ("effects", builder.Array(maker.Draft.Effects.Select(effect => builder.Object(("key", builder.String(effect.Key)),
                ("type", builder.Number(effect.Type)), ("subType", builder.Number(effect.SubType)),
                ("durationBase", builder.Number(effect.DurationBase)), ("durationMod", builder.Number(effect.DurationMod)),
                ("durationPerLevel", builder.Number(effect.DurationPerLevel)), ("chanceBase", builder.Number(effect.ChanceBase)),
                ("chanceMod", builder.Number(effect.ChanceMod)), ("chancePerLevel", builder.Number(effect.ChancePerLevel)),
                ("magnitudeBaseLow", builder.Number(effect.MagnitudeBaseLow)), ("magnitudeBaseHigh", builder.Number(effect.MagnitudeBaseHigh)),
                ("magnitudeLevelBase", builder.Number(effect.MagnitudeLevelBase)), ("magnitudeLevelHigh", builder.Number(effect.MagnitudeLevelHigh)),
                ("magnitudePerLevel", builder.Number(effect.MagnitudePerLevel)))).ToArray())))),
        ("quote", maker.Quote is not { } quote ? builder.Null() : builder.Object(("key", builder.String(quote.Key)),
            ("gold", builder.Number(quote.Gold)), ("spellPoints", builder.Number(quote.SpellPoints)), ("eligible", builder.Boolean(quote.Eligible)),
            ("reason", quote.Reason is null ? builder.Null() : builder.String(DaggerfallSpellbookPanel.SpellMakerOutcomeText(quote.Reason))),
            ("priceBreakdown", PriceBreakdown(builder, quote.PriceBreakdown)))));

    private static uint ItemMaker(UiValueBuilder builder, DaggerfallItemMakerView maker) => builder.Object(
        ("revision", builder.String(maker.Revision)), ("provider", builder.String(maker.Provider)), ("eligible", builder.Boolean(maker.Eligible)),
        ("items", builder.Array(maker.Items.Select(item => builder.Object(("key", builder.String(item.Key)), ("name", builder.String(item.Name)),
            ("capacity", builder.Number(item.Capacity)), ("quantity", builder.Number(item.Quantity)))).ToArray())),
        ("settings", builder.Array(maker.Settings.Select(setting => ItemMakerSetting(builder, setting)).ToArray())),
        ("draft", builder.Object(("item", builder.String(maker.Draft.Item)), ("name", builder.String(maker.Draft.Name)),
            ("settings", builder.Array(maker.Draft.Settings.Select(builder.String).ToArray())))),
        ("quote", maker.Quote is not { } quote ? builder.Null() : builder.Object(("key", builder.String(quote.Key)),
            ("capacity", builder.Number(quote.Capacity)), ("power", builder.Number(quote.Power)), ("gold", builder.Number(quote.Gold)),
            ("eligible", builder.Boolean(quote.Eligible)), ("reason", quote.Reason is null ? builder.Null() : builder.String(DaggerfallMakerPanels.ItemMakerOutcomeText(quote.Reason))),
            ("payloads", builder.Array(quote.Payloads.Select(setting => ItemMakerSetting(builder, setting)).ToArray())),
            ("priceBreakdown", PriceBreakdown(builder, quote.PriceBreakdown)))));

    internal static uint PotionMaker(UiValueBuilder builder, DaggerfallPotionMakerView maker) => builder.Object(
        ("revision", builder.String(maker.Revision)), ("provider", builder.String(maker.Provider)), ("eligible", builder.Boolean(maker.Eligible)),
        ("minimumIngredients", builder.Number(DaggerfallPotionMaking.MinimumIngredients)),
        ("maximumIngredients", builder.Number(DaggerfallPotionMaking.MaximumIngredients)),
        ("ingredients", builder.Array(maker.Ingredients.Select(value => builder.Object(
            ("template", builder.Number(value.Template)), ("name", builder.String(value.Name)), ("quantity", builder.Number(checked((long)value.Quantity))))).ToArray())),
        ("recipes", builder.Array(maker.Recipes.Select(value => builder.Object(
            ("key", builder.Number(value.Key)), ("name", builder.String(value.Name)), ("available", builder.Boolean(value.Available)),
            ("ingredients", builder.Array(value.Ingredients.Select(item => builder.Number(item)).ToArray())))).ToArray())));

    private static uint Merchant(UiValueBuilder builder, DaggerfallMerchantView merchant) => builder.Object(
        ("revision", builder.String(merchant.Revision)),
        ("gold", builder.String(merchant.PlayerGold.ToString(CultureInfo.InvariantCulture))),
        ("buyAvailable", builder.Boolean(merchant.CanBuy)),
        ("shopliftAvailable", builder.Boolean(merchant.CanShoplift)),
        ("sellAvailable", builder.Boolean(merchant.CanSell)),
        ("repairAvailable", builder.Boolean(merchant.CanRepair)),
        ("identifyAvailable", builder.Boolean(merchant.CanIdentify)),
        ("result", builder.String(merchant.Result)),
        ("largeTradeGold", builder.Number(DaggerfallMerchantService.LargeTradeGold)),
        // The ruleset's price for the amount last chosen on a row: the line total, breakdown, and whether it asks first.
        ("quote", merchant.Quote is not { } quote ? builder.Null() : builder.Object(
            ("item", builder.String(quote.Item)), ("side", builder.String(quote.Buying ? "buy" : "sell")),
            ("amount", builder.Number(quote.Amount)), ("total", builder.Number(quote.Total)),
            ("confirm", builder.Boolean(quote.NeedsConfirmation)),
            ("priceBreakdown", PriceBreakdown(builder, quote.PriceBreakdown)))),
        ("stock", builder.Array(merchant.Stock.Select(item => MerchantItem(builder, item, false, false)).ToArray())),
        ("playerItems", builder.Array(merchant.PlayerItems.Select(item => MerchantItem(builder, item,
            merchant.CanRepair && item.RepairCost is not null, merchant.CanIdentify && item.IdentifyCost is not null)).ToArray())),
        ("repairs", builder.Array(merchant.Repairs.Select(repair => builder.Object(
            ("requestId", builder.String(repair.RequestId)),
            ("durableItemId", builder.String(repair.DurableItemId.ToString(CultureInfo.InvariantCulture))),
            ("definition", builder.String(repair.Definition)),
            ("dueMinute", builder.Number(repair.DueMinute)),
            ("ready", builder.Boolean(repair.Ready)),
            ("label", builder.String(repair.Label)),
            ("status", builder.String(repair.Status)))).ToArray())));

    private static uint PriceBreakdown(UiValueBuilder builder, DaggerfallPriceBreakdown? breakdown) =>
        breakdown is null
            ? builder.Null()
            : builder.Array(breakdown.FormatLines().Select(builder.String).ToArray());

    private static uint MerchantItem(UiValueBuilder builder, DaggerfallMerchantItemView item, bool canRepair, bool canIdentify) => builder.Object(
        ("key", builder.String(item.Key)),
        ("definition", builder.String(item.Definition)),
        ("label", builder.String(item.Label)),
        ("icon", item.Icon is null ? builder.Null() : builder.String(item.Icon)), ("iconTint", Tint(builder, item.IconTint)),
        ("quantity", builder.String(item.Quantity.ToString(CultureInfo.InvariantCulture))),
        ("maximumQuantity", builder.Number(item.Key.StartsWith("stack:", StringComparison.Ordinal) ? checked((long)item.Quantity) : 1)),
        ("unitPrice", builder.String(item.UnitPrice.ToString(CultureInfo.InvariantCulture))),
        ("priceBreakdown", PriceBreakdown(builder, item.PriceBreakdown)),
        ("currentCondition", builder.Number(item.CurrentCondition)),
        ("maximumCondition", builder.Number(item.MaximumCondition)),
        ("identified", builder.Boolean(item.Identified)),
        ("stolen", builder.Boolean(item.Stolen)),
        ("enchanted", builder.Boolean(item.Enchanted)),
        ("canBuy", builder.Boolean(item.CanBuy)),
        ("canSell", builder.Boolean(item.CanSell)),
        ("refusal", item.Refusal is null ? builder.Null() : builder.String(item.Refusal)),
        ("canRepair", builder.Boolean(canRepair)),
        ("canIdentify", builder.Boolean(canIdentify)),
        ("repairCost", canRepair && item.RepairCost is ulong repairCost ? builder.String(repairCost.ToString(CultureInfo.InvariantCulture)) : builder.Null()),
        ("repairPriceBreakdown", canRepair && item.RepairCost is not null ? PriceBreakdown(builder, item.RepairPriceBreakdown) : builder.Null()),
        ("identifyCost", canIdentify && item.IdentifyCost is ulong identifyCost ? builder.String(identifyCost.ToString(CultureInfo.InvariantCulture)) : builder.Null()),
        ("identifyPriceBreakdown", canIdentify && item.IdentifyCost is not null ? PriceBreakdown(builder, item.IdentifyPriceBreakdown) : builder.Null()));

    private static uint Retainer(UiValueBuilder builder, DaggerfallRetainerView retainer) => builder.Object(
        ("revision", builder.String(retainer.Revision)),
        ("name", builder.String(retainer.Name)),
        ("role", builder.String(retainer.Role)),
        ("result", builder.String(retainer.Result)),
        ("retainerItems", builder.Array(retainer.RetainerItems.Select(item => RetainerItem(builder, item)).ToArray())),
        ("playerItems", builder.Array(retainer.PlayerItems.Select(item => RetainerItem(builder, item)).ToArray())));

    private static uint RetainerItem(UiValueBuilder builder, DaggerfallRetainerItemView item) => builder.Object(
        ("key", builder.String(item.Key)),
        ("label", builder.String(item.Label)),
        ("icon", item.Icon is null ? builder.Null() : builder.String(item.Icon)),
        ("iconTint", Tint(builder, item.IconTint)),
        ("quantity", builder.String(item.Quantity.ToString(CultureInfo.InvariantCulture))),
        ("maximumQuantity", builder.Number(item.Key.StartsWith("stack:", StringComparison.Ordinal) ? checked((long)item.Quantity) : 1)),
        ("value", builder.Number(item.Value)),
        ("weightKilograms", builder.Number(item.WeightKilograms)),
        ("currentCondition", builder.Number(item.CurrentCondition)),
        ("maximumCondition", builder.Number(item.MaximumCondition)),
        ("identified", builder.Boolean(item.Identified)),
        ("enchanted", builder.Boolean(item.Enchanted)),
        ("equippedSlots", builder.Array(item.EquippedSlots.Select(builder.String).ToArray())),
        ("equippedSlotLabels", builder.Array(item.EquippedSlotLabels.Select(builder.String).ToArray())),
        ("canEquip", builder.Boolean(item.CanEquip)),
        ("canUnequip", builder.Boolean(item.CanUnequip)),
        ("equipRefusal", item.EquipRefusal is null ? builder.Null() : builder.String(item.EquipRefusal)),
        ("transferRefusal", item.TransferRefusal is null ? builder.Null() : builder.String(item.TransferRefusal)));

    private static uint Death(UiValueBuilder builder, DaggerfallDeathView death) => builder.Object(
        ("active", builder.Boolean(death.Active)),
        ("screen", builder.String(death.Screen)),
        ("revision", builder.String(death.Revision.ToString(CultureInfo.InvariantCulture))),
        ("message", builder.String(death.Message)),
        ("controlsSuppressed", builder.Boolean(death.ControlsSuppressed)),
        ("cameraEffect", builder.String(death.CameraEffect == DaggerfallDeathCameraEffect.Fall ? "fall" : "none")),
        ("fadeEffect", builder.String(death.FadeEffect == DaggerfallDeathFadeEffect.ToBlack ? "to-black" : "none")),
        ("audioCue", builder.String(death.AudioCue == DaggerfallDeathAudioCue.PlayerDeath ? "player-death" : "none")),
        ("fade", builder.Number(death.Fade)),
        ("choices", builder.Array(death.Choices.Select(choice => builder.Object(
            ("action", builder.String(choice.Action)),
            ("id", builder.String(choice.Id switch
            {
                DaggerfallDeathChoiceId.NewGame => "new-game",
                DaggerfallDeathChoiceId.LoadGame => "load-game",
                DaggerfallDeathChoiceId.QuitToTitle => "quit-to-title",
                _ => "unknown",
            })),
            ("label", builder.String(choice.Label)),
            ("available", builder.Boolean(choice.Available)))).ToArray())),
        ("selected", death.Selected is { } selected ? builder.String(selected switch
        {
            DaggerfallDeathChoiceId.NewGame => "new-game",
            DaggerfallDeathChoiceId.LoadGame => "load-game",
            DaggerfallDeathChoiceId.QuitToTitle => "quit-to-title",
            _ => "unknown",
        }) : builder.Null()));

    private static uint Rest(UiValueBuilder builder, DaggerfallRestView rest) => builder.Object(
        ("hasResult", builder.Boolean(rest.HasResult)),
        ("revision", builder.String(rest.Revision.ToString(CultureInfo.InvariantCulture))),
        ("mode", rest.Mode is null ? builder.Null() : builder.String(rest.Mode)),
        ("requestedSeconds", builder.Number(rest.RequestedSeconds)),
        ("elapsedSeconds", builder.Number(rest.ElapsedSeconds)),
        ("recoveryHours", builder.Number(rest.RecoveryHours)),
        ("healthRecovered", builder.Number(rest.HealthRecovered)),
        ("fatigueRecovered", builder.Number(rest.FatigueRecovered)),
        ("spellPointsRecovered", builder.Number(rest.SpellPointsRecovered)),
        ("interruption", builder.String(DaggerfallRestPresentation.InterruptionText(rest.Interruption))),
        ("message", rest.Message is null ? builder.Null() : builder.String(rest.Message)),
        ("maximumRestHours", builder.Number(DaggerfallRestPolicy.MaximumTimedHours)),
        ("maximumLoiterHours", builder.Number(DaggerfallRestPolicy.MaximumLoiterHours)));

    private static uint Quests(UiValueBuilder builder, DaggerfallQuestPresentation quests) => builder.Object(
        ("offer", quests.Offer is not { } offer ? builder.Null() : builder.Object(
            ("instance", builder.String(offer.Identity)), ("text", builder.String(offer.Text)),
            ("diagnostics", builder.Array(offer.Diagnostics.Select(builder.String).ToArray())))),
        ("escortFaces", builder.Array(quests.EscortFaces.Select(face => builder.Object(
            ("instance", builder.String(face.InstanceId)), ("symbol", builder.String(face.Symbol)),
            ("name", builder.String(face.Name)), ("mediaId", builder.String(face.MediaId)),
            ("healthShare", face.HealthShare is double hs ? builder.Number(hs) : builder.Null()),
            ("stance", face.Stance is string st ? builder.String(st) : builder.Null()))).ToArray())),
        ("deliveries", builder.Array(quests.Deliveries.Select(message => QuestMessage(builder, message)).ToArray())),
        ("journal", builder.Object(
            ("active", builder.Array(quests.Journal.Active.Select(group => builder.Object(
                ("instance", builder.String(group.InstanceId)), ("title", builder.String(group.Title)),
                ("deadline", group.Deadline is null ? builder.Null() : builder.String(group.Deadline)),
                ("entries", builder.Array(group.Entries.Select(message => QuestMessage(builder, message)).ToArray())))).ToArray())),
            ("finished", builder.Array(quests.Journal.Finished.Select(group => builder.Object(
                ("instance", builder.String(group.InstanceId)), ("title", builder.String(group.Title)),
                ("succeeded", builder.Boolean(group.Succeeded)), ("status", builder.String(group.Status)),
                ("entries", builder.Array(group.Entries.Select(message => QuestMessage(builder, message)).ToArray())))).ToArray())))),
        ("pending", quests.Pending is null ? builder.Null() : QuestMessage(builder, quests.Pending)));

    /// <summary>A help or tutorial page: its title and its paragraphs, each words and the controls it names.</summary>
    private static uint HelpPage(UiValueBuilder builder, DaggerfallHelpPage page) => builder.Object(("title", builder.String(page.Title)),
        ("paragraphs", builder.Array(page.Paragraphs.Select(paragraph => builder.Array(paragraph.Select(segment => segment.Action is { } action
            ? builder.Object(("action", builder.String(action))) : builder.Object(("text", builder.String(segment.Text!)))).ToArray())).ToArray())));

    private static uint Notebook(UiValueBuilder builder, DaggerfallNotebookPresentation notebook) => builder.Object(
        ("revision", builder.String(notebook.Revision)),
        ("book", notebook.Book is null ? builder.Null() : builder.Object(
            ("id", builder.Number(notebook.Book.BookId)), ("title", builder.String(notebook.Book.Title)),
            ("author", builder.String(notebook.Book.Author)), ("page", builder.Number(notebook.Book.Page)),
            ("pageCount", builder.Number(notebook.Book.PageCount)), ("heading", builder.String(notebook.Book.Heading)),
            ("text", builder.String(notebook.Book.Text)), ("initial", builder.Boolean(notebook.Book.Initial)))),
        ("notes", builder.Array(notebook.Notes.Select(note => builder.Object(
            ("id", builder.String(note.Id)), ("text", builder.String(note.Text)))).ToArray())));

    private static uint QuestMessage(UiValueBuilder builder, DaggerfallQuestRenderedMessage message) => builder.Object(
        ("entryId", message.EntryId is null ? builder.Null() : builder.String(message.EntryId)),
        ("instance", builder.String(message.InstanceId)),
        ("message", builder.Number(message.MessageId)),
        ("delivery", builder.String(message.Delivery.ToString().ToLowerInvariant())),
        ("heading", builder.String(DaggerfallQuestMessageDeliveries.Heading(message.Delivery))),
        ("text", builder.String(message.Text)),
        ("signoff", message.Signoff is null ? builder.Null() : builder.String(message.Signoff)),
        ("promptId", message.PromptId is null ? builder.Null() : builder.String(message.PromptId)),
        ("options", builder.Array((message.Options ?? []).Select(option => builder.Object(
            ("id", builder.Number(option.Id)), ("label", builder.String(option.Label)))).ToArray())),
        ("diagnostics", builder.Array(message.Diagnostics.Select(builder.String).ToArray())));

    private static uint Art(UiValueBuilder builder, DaggerfallUiArt art)
    {
        uint[] images = art.Images.Select(image => image.Display is not { } display
            ? ArtImage(builder, image)
            : ArtImage(builder, image, ("display", builder.Object(
                    ("scale", builder.Number(display.Scale)),
                    ("slice", display.Slice is null ? builder.Null() : builder.Array(display.Slice.Select(inset => builder.Number(inset)).ToArray())),
                    ("hotspot", display.Hotspot is null ? builder.Null() : builder.Array(display.Hotspot.Select(value => builder.Number(value)).ToArray())))))).ToArray();
        return art.TitleScene is { } scene && art.TitleTown is { } town
            ? builder.Object(("revision", builder.String(art.Revision)), ("images", builder.Array(images)), ("titleScene", TitleScene(builder, scene, town)))
            : builder.Object(("revision", builder.String(art.Revision)), ("images", builder.Array(images)));
    }

    /// <summary>The title scene the page animates over <paramref name="town"/>: its layers by media identity, their places, the town's lights and the logo.</summary>
    private static uint TitleScene(UiValueBuilder builder, DaggerfallTitleScene scene, string town)
    {
        uint Rect(DaggerfallTitleRect rect) => builder.Object(("x", builder.Number(rect.X)), ("y", builder.Number(rect.Y)),
            ("width", builder.Number(rect.Width)), ("height", builder.Number(rect.Height)));
        return builder.Object(("town", builder.Object(("id", builder.String(town)), ("width", builder.Number(scene.TownWidth)), ("height", builder.Number(scene.TownHeight)))),
            ("clouds", builder.Object(("id", builder.String(scene.Clouds.Image.MediaId)), ("drift", builder.Number(scene.Clouds.Drift)),
                ("cycleSeconds", builder.Number(scene.Clouds.CycleSeconds)))),
            ("sea", builder.Object(("id", builder.String(scene.Sea.Image.MediaId)), ("place", Rect(scene.Sea.Place)),
                ("frames", builder.Number(scene.Sea.Frames)), ("framesPerSecond", builder.Number(scene.Sea.FramesPerSecond)))),
            ("window", builder.Object(("id", builder.String(scene.Window.Image.MediaId)), ("width", builder.Number(scene.Window.Width)),
                ("height", builder.Number(scene.Window.Height)), ("opening", Rect(scene.Window.Opening)),
                ("flames", builder.Array(scene.Window.Flames.Select(flame => builder.Object(("x", builder.Number(flame.X)), ("y", builder.Number(flame.Y)),
                    ("radius", builder.Number(flame.Radius)))).ToArray())))),
            ("lights", builder.Array(scene.Lights.Select(light => builder.Object(("x", builder.Number(light.X)), ("y", builder.Number(light.Y)),
                ("lamp", builder.Boolean(light.Lamp)))).ToArray())),
            ("logo", builder.Object(("id", builder.String(scene.Logo.Image.MediaId)), ("place", Rect(scene.Logo.Place)))));
    }

    /// <summary>One delivered image: its identity and data URL, whether it is refreshed art drawn smoothed, and any further fields.</summary>
    private static uint ArtImage(UiValueBuilder builder, DaggerfallUiArtImage image, params (string, uint)[] fields) =>
        builder.Object([("id", builder.String(image.Id)), ("image", builder.String(image.Image)),
            .. image.Smooth ? [("smooth", builder.Boolean(true))] : Array.Empty<(string, uint)>(), .. fields]);

    private static uint Inventory(UiValueBuilder builder, InventoryPresentation value)
    {
        uint[] items = value.Items.Select(item => Item(builder, item)).ToArray();
        uint[] slots = value.Slots.Select(slot => builder.Object(
            ("id", builder.String(slot.Id)), ("label", builder.String(slot.Label)),
            ("itemKey", slot.ItemKey is null ? builder.Null() : builder.String(slot.ItemKey)), ("group", builder.String(slot.Group)))).ToArray();
        return builder.Object(("revision", builder.String(value.Revision)), ("message", builder.String(value.Message)),
            ("gridCapacity", builder.Number(DaggerfallEquipmentMoves.GridCapacity)),
            ("encumbrance", value.Encumbrance is { } encumbrance ? builder.Object(
                ("currentClassicUnits", builder.Number(encumbrance.CurrentClassicUnits)), ("maximumClassicUnits", builder.Number(encumbrance.MaximumClassicUnits)),
                ("canMove", builder.Boolean(encumbrance.CanMove)),
                ("currentKilograms", builder.Number(encumbrance.CurrentKilograms)), ("maximumKilograms", builder.Number(encumbrance.MaximumKilograms))) : builder.Null()),
            ("currency", value.Currency is { } currency ? builder.Object(
                ("gold", builder.String(currency.Gold.ToString(CultureInfo.InvariantCulture))), ("lettersOfCredit", builder.String(currency.LettersOfCredit.ToString(CultureInfo.InvariantCulture))),
                ("accountGold", builder.String(currency.AccountGold.ToString(CultureInfo.InvariantCulture)))) : builder.Null()),
            ("bank", value.Bank is { } bank ? builder.Object(
                ("currentRegion", builder.Number(bank.CurrentRegion)),
                ("currentRegionName", builder.String(bank.CurrentRegionName)),
                ("currentBalance", builder.String(bank.CurrentBalance)),
                ("maximumNewLoan", builder.String(bank.MaximumNewLoan.ToString(CultureInfo.InvariantCulture))),
                ("loan", bank.Loan is { } loan ? builder.Object(
                    ("principal", builder.String(loan.Principal)),
                    ("remaining", builder.String(loan.Remaining)),
                    ("dueMinute", builder.Number(loan.DueMinute)),
                    ("daysRemaining", builder.Number(loan.DaysRemaining)),
                    ("defaulted", builder.Boolean(loan.Defaulted))) : builder.Null()),
                ("accounts", builder.Array(bank.Accounts.Select(account => builder.Object(
                    ("region", builder.Number(account.Region)), ("regionName", builder.String(account.RegionName)),
                    ("gold", builder.String(account.Gold)))).ToArray())),
                ("actions", builder.Array((bank.Actions ?? []).Select(action => builder.Object(
                    ("action", builder.String(action.Action)), ("label", builder.String(action.Label)),
                    ("available", builder.Boolean(action.Available)), ("takesAmount", builder.Boolean(action.TakesAmount)),
                    ("minimum", builder.Number(action.Minimum)), ("maximum", builder.Number(action.Maximum)),
                    ("refusal", action.Refusal is null ? builder.Null() : builder.String(action.Refusal)))).ToArray()))) : builder.Null()),
            ("equipmentChange", value.EquipmentChange is { } change ? builder.Object(
                ("cue", builder.String(change.Cue)), ("rightHandDelayMilliseconds", builder.Number(change.RightHandDelayMilliseconds)),
                ("leftHandDelayMilliseconds", builder.Number(change.LeftHandDelayMilliseconds))) : builder.Null()),
            ("items", builder.Array(items)), ("slots", builder.Array(slots)),
            ("glints", value.Glints is { } glints ? builder.Object(("magic", Glint(builder, glints.Magic)), ("coins", Glint(builder, glints.Coins))) : builder.Null()),
            ("categories", builder.Array((value.Categories ?? []).Select(category => builder.Object(
                ("id", builder.String(category.Id)), ("label", builder.String(category.Label)))).ToArray())));
    }

    private static uint Item(UiValueBuilder builder, InventoryItemPresentation item) => builder.Object(
        ("key", builder.String(item.Key)), ("definition", builder.String(item.Definition)),
        ("label", builder.String(item.Label)), ("quantity", builder.String(item.Quantity)),
        ("weight", builder.Number(item.Weight)), ("weightKilograms", builder.Number(item.WeightKilograms)), ("value", builder.Number(item.Value)),
        ("details", builder.String(item.Details)), ("detailsStateFacts", builder.Boolean(item.DetailsStateFacts)),
        ("notes", builder.Array(item.Notes.Select(builder.String).ToArray())), ("icon", item.Icon is null ? builder.Null() : builder.String(item.Icon)), ("iconTint", Tint(builder, item.IconTint)),
        ("condition", item.Condition is { } condition ? builder.Object(("current", builder.Number(condition.Current)),
            ("maximum", builder.Number(condition.Maximum)), ("percentage", builder.Number(condition.Percentage)),
            ("broken", builder.Boolean(condition.Broken)), ("low", builder.Boolean(condition.Low))) : builder.Null()),
        ("identified", builder.Boolean(item.Identified)), ("enchanted", builder.Boolean(item.Enchanted)),
        ("lit", item.Lit is bool lit ? builder.Boolean(lit) : builder.Null()),
        ("gridSlot", item.GridSlot is int slot ? builder.Number(slot) : builder.Null()),
        ("equippedSlots", builder.Array(item.EquippedSlots.Select(builder.String).ToArray())),
        ("compatibleSlots", builder.Array(item.CompatibleSlots.Select(builder.String).ToArray())),
        ("canUse", builder.Boolean(item.CanUse)), ("canUseMagic", builder.Boolean(item.CanUseMagic)), ("canEquip", builder.Boolean(item.CanEquip)),
        ("equipRefusal", item.EquipRefusal is null ? builder.Null() : builder.String(item.EquipRefusal)),
        ("category", builder.String(item.Category)), ("stackable", builder.Boolean(item.Stackable)),
        ("dropRefusal", item.DropRefusal is null ? builder.Null() : builder.String(item.DropRefusal)),
        ("stats", builder.Array((item.Stats ?? []).Select(stat => Stat(builder, stat)).ToArray())),
        ("comparison", item.Comparison is not { } comparison ? builder.Null() : builder.Object(
            ("item", builder.String(comparison.Item)), ("label", builder.String(comparison.Label)), ("slot", builder.String(comparison.Slot)),
            ("stats", builder.Array(comparison.Stats.Select(stat => Stat(builder, stat)).ToArray())))));

    private static uint Glint(UiValueBuilder builder, InventoryGlintPresentation glint) => builder.Object(
        ("media", builder.String(glint.Media)), ("width", builder.Number(glint.Width)), ("height", builder.Number(glint.Height)),
        ("frames", builder.Array(glint.Frames.Select(frame => builder.Object(("x", builder.Number(frame.X)), ("y", builder.Number(frame.Y)),
            ("width", builder.Number(frame.Width)), ("height", builder.Number(frame.Height)))).ToArray())),
        ("framesPerSecond", builder.Number(glint.FramesPerSecond)),
        ("slot", builder.Object(("x", builder.Number(glint.Slot.X)), ("y", builder.Number(glint.Slot.Y)),
            ("width", builder.Number(glint.Slot.Width)), ("height", builder.Number(glint.Slot.Height)))));

    private static uint Stat(UiValueBuilder builder, ItemStatPresentation stat) => builder.Object(
        ("label", builder.String(stat.Label)), ("text", builder.String(stat.Text)), ("score", builder.Number(stat.Score)));

    /// <summary>The images the shown item rows draw: each icon and the mask a tinted one applies through.</summary>
    private static IEnumerable<string> IconArt(IEnumerable<InventoryItemPresentation> items, IEnumerable<DaggerfallMerchantItemView> rows) =>
        items.Select(item => (item.Icon, item.IconTint)).Concat(rows.Select(row => (row.Icon, row.IconTint)))
            .SelectMany(icon => new[] { icon.Icon, icon.IconTint?.Mask }).OfType<string>().Distinct(StringComparer.Ordinal);

    /// <summary>How refreshed art is drawn in a dye or metal: the colour, brightness and the mask it applies through.</summary>
    private static uint Tint(UiValueBuilder builder, PaperDollTint? tint) => tint is null ? builder.Null() : builder.Object(
        ("color", builder.String(tint.Color)), ("brightness", builder.Number(tint.Brightness)), ("mask", builder.String(tint.Mask)));

    private static uint Loot(UiValueBuilder builder, LootPresentation value) => builder.Object(
        ("container", builder.String(value.Container)), ("revision", builder.String(value.Revision)),
        ("title", builder.String(value.Title)), ("items", builder.Array(value.Items.Select(item => Item(builder, item)).ToArray())),
        ("message", builder.String(value.Message)));

    private static readonly (string Id, string Label)[] SkillGroups =
        [("primary", "Primary skills"), ("major", "Major skills"), ("minor", "Minor skills"), ("miscellaneous", "Miscellaneous skills")];

    private static uint Character(UiValueBuilder builder, CharacterSheetPresentation value, bool creationAvailable, bool levelUpAvailable)
    {
        uint Description(string? text) => text is null ? builder.Null() : builder.String(text);
        uint Stat(CharacterStatPresentation stat) => builder.Object(("id", builder.String(stat.Id)),
            ("label", builder.String(stat.Label)), ("value", builder.Number(stat.Value)), ("permanent", builder.Number(stat.Permanent)),
            ("description", Description(stat.Description)));
        uint Requirement(CharacterGuildRequirementPresentation? rank) => rank is null ? builder.Null() : builder.Object(
            ("rank", builder.Number(rank.Rank)), ("reputation", builder.Number(rank.Reputation)),
            ("highSkill", builder.Number(rank.HighSkill)), ("lowSkill", builder.Number(rank.LowSkill)));
        uint creation = value.Creation is null ? builder.Null() : Creation(builder, value.Creation);
        uint identity = value.Identity is null ? builder.Null() : Identity(builder, value.Identity);
        return builder.Object(("name", builder.String(value.Name)),
            ("attributes", builder.Array(value.Attributes.Select(Stat).ToArray())),
            // Each skill with its career group and uses toward the next rise, and the groups in the order the sheet shows them.
            ("skills", builder.Array(value.Skills.Select(skill => skill.Progress is not { } progress ? Stat(skill) : builder.Object(
                ("id", builder.String(skill.Id)), ("label", builder.String(skill.Label)), ("value", builder.Number(skill.Value)),
                ("permanent", builder.Number(skill.Permanent)), ("group", builder.String(progress.Group)),
                ("uses", builder.Number(progress.Uses)), ("usesNeeded", builder.Number(progress.UsesNeeded)),
                ("mastered", builder.Boolean(progress.Mastered)))).ToArray())),
            ("skillGroups", builder.Array(SkillGroups.Select(group => builder.Object(
                ("id", builder.String(group.Id)), ("label", builder.String(group.Label)))).ToArray())),
            ("resources", builder.Array(value.Resources.Select(resource => builder.Object(
                ("id", builder.String(resource.Id)), ("label", builder.String(resource.Label)),
                ("current", builder.Number(resource.Current)), ("maximum", builder.Number(resource.Maximum)),
                ("description", Description(resource.Description)))).ToArray())),
            ("progression", builder.Object(("level", builder.Number(value.Progression.Level)), ("experience", builder.Number(value.Progression.Experience)),
                ("skillProgress", value.Progression.SkillProgress is int progress ? builder.Number(progress) : builder.Null()),
                ("nextLevelSkillProgress", value.Progression.NextLevelSkillProgress is int next ? builder.Number(next) : builder.Null()),
                ("pendingLevelUp", builder.Boolean(value.Progression.PendingLevelUp)))),
            ("equipment", builder.Array(value.Equipment.Select(item => builder.Object(("label", builder.String(item.Label)),
                ("slots", builder.Array(item.Slots.Select(builder.String).ToArray())), ("details", builder.String(item.Details)),
                ("condition", item.Condition is null ? builder.Null() : builder.Object(("current", builder.Number(item.Condition.Current)),
                    ("maximum", builder.Number(item.Condition.Maximum)), ("percentage", builder.Number(item.Condition.Percentage)), ("broken", builder.Boolean(item.Condition.Broken)),
                    ("low", builder.Boolean(item.Condition.Low)))),
                ("identified", builder.Boolean(item.Identified)))).ToArray())),
            ("resistances", builder.Array(value.Resistances.Select(Stat).ToArray())),
            ("affiliations", builder.Array(value.Affiliations.Select(affiliation => builder.Object(
                ("faction", builder.String(affiliation.Faction)), ("guildGroup", builder.String(affiliation.GuildGroup)),
                ("rank", builder.Number(affiliation.Rank)), ("reputation", builder.Number(affiliation.Reputation)),
                ("recognition", builder.Number(affiliation.Recognition)),
                ("currentRequirement", Requirement(affiliation.CurrentRequirement)),
                ("nextRequirement", Requirement(affiliation.NextRequirement)),
                ("daysUntilReview", affiliation.DaysUntilReview is int days ? builder.Number(days) : builder.Null()),
                ("privileges", builder.Array((affiliation.Privileges ?? []).Select(builder.String).ToArray())),
                ("rankTitle", affiliation.RankTitle is null ? builder.Null() : builder.String(affiliation.RankTitle)),
                ("description", Description(affiliation.Description)))).ToArray())),
            ("legalStandings", builder.Array((value.LegalStandings ?? []).Select(standing => builder.Object(
                ("region", builder.Number(standing.Region)), ("regionName", builder.String(standing.RegionName)),
                ("reputation", builder.Number(standing.Reputation)), ("standing", builder.String(standing.Standing)),
                ("banished", builder.Boolean(standing.Banished)), ("current", builder.Boolean(standing.Current)),
                ("label", builder.String(standing.Label)), ("description", Description(standing.Description)))).ToArray())),
            ("history", value.History is null ? builder.Null() : builder.Object(("biography", builder.Array(value.History.Biography.Select(builder.String).ToArray())))),
            ("grantedSkills", builder.Array((value.GrantedSkills ?? []).Select(skill => builder.Object(
                ("id", builder.String(skill.SkillId)), ("tier", builder.String(skill.Tier.ToString().ToLowerInvariant())),
                ("label", builder.String(DaggerfallCharacterState.Label(skill.SkillId))),
                ("tierLabel", builder.String(skill.Tier switch
                {
                    DaggerfallCareerSkillTier.Primary => "Primary skill",
                    DaggerfallCareerSkillTier.Major => "Major skill",
                    _ => "Minor skill",
                })))).ToArray())),
            ("creationAvailable", builder.Boolean(creationAvailable)), ("creation", creation),
            ("levelUp", !levelUpAvailable || value.LevelUp is null ? builder.Null() : LevelUp(builder, value.LevelUp)),
            // The media the sheet draws from, so a consumer resolves published identities rather than
            // reconstructing a race's file names. An actor that declares no race publishes none.
            ("identity", identity),
            ("paperDoll", value.PaperDoll is null ? builder.Null() : PaperDoll(builder, value.PaperDoll)));
    }

    private static uint PaperDoll(UiValueBuilder builder, PaperDollPresentation doll)
    {
        uint Layer(PaperDollLayerPresentation layer) => builder.Object(
            ("kind", builder.String(layer.Kind)), ("mediaId", builder.String(layer.MediaId)),
            ("x", builder.Number(layer.X)), ("y", builder.Number(layer.Y)), ("width", builder.Number(layer.Width)), ("height", builder.Number(layer.Height)),
            ("clipTop", layer.ClipTop is double top ? builder.Number(top) : builder.Null()),
            ("clipBottom", layer.ClipBottom is double bottom ? builder.Number(bottom) : builder.Null()),
            ("mask", layer.Mask is null ? builder.Null() : builder.String(layer.Mask)),
            ("maskRect", layer.MaskRect is not { } mask ? builder.Null() : builder.Object(
                ("x", builder.Number(mask.X)), ("y", builder.Number(mask.Y)), ("width", builder.Number(mask.Width)), ("height", builder.Number(mask.Height)))),
            ("smooth", builder.Boolean(layer.Smooth)),
            ("tint", Tint(builder, layer.Tint)),
            ("slot", layer.Slot is null ? builder.Null() : builder.String(layer.Slot)));
        return builder.Object(("width", builder.Number(doll.Width)), ("height", builder.Number(doll.Height)),
            ("background", Layer(doll.Background)), ("layers", builder.Array(doll.Layers.Select(Layer).ToArray())),
            ("unplaced", builder.Array(doll.Unplaced.Select(builder.String).ToArray())));
    }

    private static uint LevelUp(UiValueBuilder builder, DaggerfallLevelUpPresentation levelUp) => builder.Object(
        ("title", builder.String(levelUp.Title)),
        ("level", builder.Number(levelUp.Level)), ("bonusPool", builder.Number(levelUp.BonusPool)),
        ("remainingPoints", builder.Number(levelUp.RemainingPoints)), ("healthGain", builder.Number(levelUp.HealthGain)),
        ("canCommit", builder.Boolean(levelUp.CanCommit)),
        ("attributes", builder.Array(levelUp.Attributes.Select(attribute => builder.Object(
            ("id", builder.String(attribute.Id)), ("label", builder.String(attribute.Label)),
            ("permanent", builder.Number(attribute.Permanent)), ("live", builder.Number(attribute.Live)),
            ("pending", builder.Number(attribute.Pending)), ("canAllocate", builder.Boolean(attribute.CanAllocate)))).ToArray())));

    private static uint Custom(UiValueBuilder builder, DaggerfallCustomCareerPresentation custom) => builder.Object(
        ("name", builder.String(custom.Current.Name)),
        ("primarySkills", builder.Array(custom.Current.PrimarySkills.Select(builder.String).ToArray())),
        ("majorSkills", builder.Array(custom.Current.MajorSkills.Select(builder.String).ToArray())),
        ("minorSkills", builder.Array(custom.Current.MinorSkills.Select(builder.String).ToArray())),
        ("hitPointsPerLevel", builder.Number(custom.Current.HitPointsPerLevel)),
        ("advantages", Traits(builder, custom.Current.Advantages)),
        ("disadvantages", Traits(builder, custom.Current.Disadvantages)),
        ("eligibility", builder.Array(custom.Eligibility.Select(builder.String).ToArray())),
        ("skills", builder.Array(custom.Skills.Select(skill => builder.Object(("id", builder.String(skill)), ("label", builder.String(DaggerfallCharacterState.Label(skill))))).ToArray())),
        ("advantageOptions", TraitOptions(builder, custom.SupportedAdvantages)),
        ("disadvantageOptions", TraitOptions(builder, custom.SupportedDisadvantages)),
        ("hitPointsPerLevelRange", builder.Object(("minimum", builder.Number(DaggerfallCustomCareerPolicy.MinimumHp)),
            ("maximum", builder.Number(DaggerfallCustomCareerPolicy.MaximumHp)), ("default", builder.Number(DaggerfallCustomCareerPolicy.DefaultHp)))),
        ("skillCounts", builder.Object(("primary", builder.Number(DaggerfallCustomCareerPolicy.PrimarySkillCount)),
            ("major", builder.Number(DaggerfallCustomCareerPolicy.MajorSkillCount)), ("minor", builder.Number(DaggerfallCustomCareerPolicy.MinorSkillCount)))),
        ("traitSlots", builder.Number(DaggerfallCustomCareerPolicy.TraitSlots)));

    private static uint TraitOptions(UiValueBuilder builder, IEnumerable<string> options) => builder.Array(options.Select(option => builder.Object(
        ("id", builder.String(option)), ("label", builder.String(DaggerfallCustomCareerPolicy.TraitLabel(option))))).ToArray());

    private static uint Creation(UiValueBuilder builder, DaggerfallCharacterCreationPresentation creation) => builder.Object(
        ("editing", builder.Boolean(creation.Editing)),
        ("mode", creation.Mode is null ? builder.Null() : builder.String(creation.Mode)),
        ("classQuestionsAvailable", builder.Boolean(creation.ClassQuestionsAvailable)),
        ("blocked", builder.Array(creation.Blocked.Select(builder.String).ToArray())),
        ("quickStartBlocked", creation.QuickStartBlocked is null ? builder.Null() : builder.String(creation.QuickStartBlocked)),
        ("genders", builder.Array(Enum.GetValues<DaggerfallCharacterGender>().Select(gender => builder.Object(
            ("id", builder.String(gender == DaggerfallCharacterGender.Female ? "female" : "male")),
            ("label", builder.String(gender == DaggerfallCharacterGender.Female ? "Female" : "Male")))).ToArray())),
        ("classQuiz", creation.ClassQuiz is null ? builder.Null() : ClassQuiz(builder, creation.ClassQuiz)),
        ("current", builder.Object(("name", builder.String(creation.Current.Name)), ("race", builder.String(creation.Current.RaceId)),
            ("gender", builder.String(creation.Current.Gender == DaggerfallCharacterGender.Female ? "female" : "male")), ("faceIndex", builder.Number(creation.Current.FaceIndex)),
            ("reflexes", builder.Number((int)creation.Current.Reflexes)), ("career", builder.String(creation.Current.CareerId)))),
        ("races", Choices(builder, creation.Races)), ("careers", Choices(builder, creation.Careers)),
        ("faces", builder.Array(creation.Faces.Select(face => builder.Object(("index", builder.Number(face.Index)), ("mediaId", builder.String(face.MediaId)))).ToArray())),
        ("reflexes", builder.Array(creation.Reflexes.Select(reflex => builder.Object(("value", builder.Number(reflex.Value)), ("label", builder.String(reflex.Label)))).ToArray())),
        ("custom", creation.Custom is null ? builder.Null() : Custom(builder, creation.Custom)),
        ("summary", creation.Summary is null ? builder.Null() : builder.Array(creation.Summary.Select(builder.String).ToArray())),
        ("background", creation.Background is null ? builder.Null() : Background(builder, creation.Background)));

    private static uint ClassQuiz(UiValueBuilder builder, DaggerfallClassQuizPresentation quiz) => builder.Object(
        ("answered", builder.Number(quiz.Answered)), ("total", builder.Number(quiz.Total)),
        ("question", builder.Object(("number", builder.Number(quiz.Question.Number)), ("text", builder.String(quiz.Question.Text)),
            ("answers", builder.Array(quiz.Question.Answers.Select((answer, index) => builder.Object(
                ("index", builder.Number(index)), ("text", builder.String(answer.Text)))).ToArray())))));

    private static uint Background(UiValueBuilder builder, DaggerfallCharacterBackgroundPresentation background) => builder.Object(
        ("biographyClassIndex", builder.Number(background.BiographyClassIndex)),
        ("biography", builder.Array(background.Biography.Select(builder.String).ToArray())),
        ("attributeBonusPool", builder.Number(background.AttributeBonusPool)), ("remainingAttributePoints", builder.Number(background.RemainingAttributePoints)),
        ("primarySkillPoints", builder.Number(background.PrimarySkillPoints)), ("majorSkillPoints", builder.Number(background.MajorSkillPoints)), ("minorSkillPoints", builder.Number(background.MinorSkillPoints)),
        ("questions", builder.Array(background.Questions.Select(question => builder.Object(("number", builder.Number(question.Number)), ("text", builder.String(question.Text)),
            ("selectedLetter", question.SelectedLetter is null ? builder.Null() : builder.String(question.SelectedLetter)), ("answers", builder.Array(question.Answers.Select(answer => builder.Object(("letter", builder.String(answer.Letter)), ("text", builder.String(answer.Text)))).ToArray())))).ToArray())),
        ("attributes", builder.Array(background.Attributes.Select(attribute => builder.Object(("id", builder.String(attribute.Id)), ("label", builder.String(attribute.Label)),
            ("rolled", builder.Number(attribute.Rolled)), ("allocated", builder.Number(attribute.Allocated)), ("value", builder.Number(attribute.Value)), ("maximum", builder.Number(attribute.Maximum)), ("canAllocate", builder.Boolean(attribute.CanAllocate)))).ToArray())),
        ("skills", builder.Array(background.Skills.Select(skill => builder.Object(("id", builder.String(skill.Id)), ("label", builder.String(skill.Label)), ("tier", builder.String(skill.Tier)),
            ("rolled", builder.Number(skill.Rolled)), ("allocated", builder.Number(skill.Allocated)), ("biographyBonus", builder.Number(skill.BiographyBonus)), ("value", builder.Number(skill.Value)), ("canAllocate", builder.Boolean(skill.CanAllocate)))).ToArray())),
        ("startingGrants", builder.Array(background.StartingGrants.Select(grant => builder.Object(("itemId", builder.String(grant.ItemId)), ("label", builder.String(grant.Label)), ("templateIndex", builder.Number(grant.TemplateIndex)), ("quantity", builder.Number((long)grant.Quantity)), ("sourceEffect", builder.String(grant.SourceEffect)))).ToArray())));

    private static uint Choices(UiValueBuilder builder, IEnumerable<DaggerfallCharacterChoice> choices) => builder.Array(choices.Select(choice => builder.Object(
        ("id", builder.String(choice.Id)), ("label", builder.String(choice.Label)), ("available", builder.Boolean(choice.Available)),
        ("restriction", choice.Restriction is null ? builder.Null() : builder.String(choice.Restriction)))).ToArray());

    private static uint Traits(UiValueBuilder builder, IEnumerable<DaggerfallCustomCareerTrait> traits) => builder.Array(traits
        .Select(trait => builder.Object(("id", builder.String(trait.Id)), ("target", trait.Target is null ? builder.Null() : builder.String(trait.Target)))).ToArray());

    private static uint Identity(UiValueBuilder builder, CharacterIdentityPresentation identity) => builder.Object(
        ("race", builder.String(identity.Race)), ("raceLabel", builder.String(identity.Race.Length == 0 ? "" : DaggerfallCharacterState.Label(identity.Race))), ("donorRaceId", builder.Number(identity.DonorRaceId)), ("portrait", builder.String(identity.Portrait)),
        ("gender", builder.String(identity.Gender)), ("faceIndex", builder.Number(identity.FaceIndex)), ("career", builder.String(identity.Career)), ("careerLabel", builder.String(identity.CareerLabel)),
        ("racialOverride", identity.RacialOverride is not { } racial ? builder.Null() : builder.Object(
            ("name", builder.String(racial.Name)), ("vampireClan", identity.VampireClan is null ? builder.Null() : builder.String(identity.VampireClan)), ("beastForm", builder.Boolean(racial.State.BeastForm)),
            ("suppressInventory", builder.Boolean(racial.SuppressInventory)))),
        ("media", Media(builder, identity.Media)), ("selectedMedia", Media(builder, identity.SelectedMedia ?? [])));

    private static uint Media(UiValueBuilder builder, IEnumerable<CharacterMediaIdentity> media) => builder.Array(media
        .Select(value => builder.Object(("layer", builder.String(value.Layer)), ("mediaId", builder.String(value.MediaId)))).ToArray());

    private static uint Composition(UiValueBuilder builder, ResolvedCompositionIdentity identity) => builder.Object(
        ("bundle", builder.String(identity.Bundle.Value)),
        ("ruleset", builder.String(identity.Ruleset.Value)),
        ("contentPacks", builder.Array(identity.ContentPacks.Select(pack => builder.String(pack.Value)).ToArray())),
        ("tuning", builder.String(identity.Tuning.Value)));

    private uint ResourceRow(UiValueBuilder builder, PlayerActorState player, DaggerfallHudResourceDefinition resource)
    {
        CharacterResourcePresentation value = DaggerfallCharacterPresentation.Resource(player, resource);
        return builder.Object(("id", builder.String(value.Id)), ("label", builder.String(value.Label)), ("current", builder.Number(value.Current)), ("maximum", builder.Number(value.Maximum)));
    }


    /// <summary>The wire name of the entry-screen mode, stated once for the projection and its readers.</summary>
    internal const string TitleModeName = "title";

    /// <summary>The wire name of the mode the product decided, lowercased for a thin DOM consumer.</summary>
    private static string Mode(ProductMode mode) => mode switch
    {
        ProductMode.Title => TitleModeName,
        ProductMode.Playing => "playing",
        ProductMode.Paused => "paused",
        ProductMode.Modal => "modal",
        ProductMode.Dead => "dead",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), $"{mode} has no wire name."),
    };

    public void Dispose() => _hud.Dispose();
}
