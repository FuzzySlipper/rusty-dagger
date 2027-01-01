using Rusty.Engine;
using Rusty.Engine.Debugging;
using Rusty.Engine.Persistence;
using Rusty.Engine.Interaction;
using System.Runtime.ExceptionServices;
using RustyWorlds.Loading;
using RustyWorlds.Presentation;
using RustyWorlds.Saving;
using WorldRpg.Kit;

namespace WorldRpg.Host;

/// <summary>Reference host lifecycle and explicit built-in ruleset selection.</summary>
public sealed class WorldRpgProduct : IEngineProduct, IDebugCommandModuleSource
{
    /// <summary>How many recent mode decisions are kept for diagnosis.</summary>
    public const int ModeHistoryLimit = 16;

    /// <summary>Engine persistence scope for ordinary menu saves.</summary>
    private const string SaveStoreScope = "worldrpg.saves";

    /// <summary>The label of the Host's one quick-save slot.</summary>
    private const string QuickSaveLabel = "Quick save";

    /// <summary>The key of the Host's one quick-save slot, which quick save overwrites and quick load reads.</summary>
    private const string QuickSaveKey = "quick";

    /// <summary>The slots the game saves itself to, which no save by hand goes to.</summary>
    private static readonly AutosaveSlots AutoSlots = new("auto", 3);

    /// <summary>The one Host-owned catalog and payload owner used by ordinary menu save actions.</summary>
    private WorldRpgSaveSlots SaveSlots => _saveSlots ??= new WorldRpgSaveSlots(_context.Engine, SaveStoreScope);

    /// <summary>Engine persistence scope for the game bundle the player last chose at the entry screen.</summary>
    private const string BundleChoiceScope = "worldrpg.bundle";
    private const string BundleChoiceKey = "selected";

    private readonly ProductCreateContext _context;
    // The containers installed beside the product, opened at create and kept for the product's life, or until an
    // import on the entry screen installs them again.
    private IReadOnlyList<InstalledContent> _installed = [];
    // The bundle the product was created to start, which an entry-screen import composes again.
    private readonly GameBundleId _startBundle;
    // Whether the launch named the start bundle, which then starts in place of the remembered choice.
    private readonly bool _launchNamed;
    // The game composed now; null while the product runs the unavailable screen and no game can be played.
    private ResolvedGameComposition? _composition;
    private IGameRuleset? _ruleset;
    // The ruleset a caller composed explicitly, which every offered bundle must use; null selects built-ins.
    private readonly IGameRuleset? _explicitRuleset;
    private IReadOnlyList<GameBundleSummary>? _bundleOptions;
    private ProductStateStore<string>? _bundleChoice;
    private string? _bundleNotice;
    // What the player pressed to start under a game chosen at the entry screen, done once that game runs; also the
    // Begin a defeat's New game presses again in the fresh entry-screen session that replaced the defeated one.
    private GameBundleStart? _bundleStart;
    private readonly List<ProductModeChange> _modeHistory = [];
    private WorldRpgSaveSlots? _saveSlots;
    // The session whose save is being written, and what it hears once that has ended.
    private (IGameSession Of, Action<WorldRpgSaveSlotEntry?> Ended)? _saving;
    // The game has been taken for its last save, and the product closes once that is written.
    private bool _quitting;
    // The last update of the game broke down, so what it left must not be written over a good save.
    private bool _brokeDown;
    private IGameSession? _warmedUp;
    private IGameSession _session;
    // The Engine's debug catalogue, kept so each installed session registers its modules; null until the Engine hands it over.
    private IDebugCommandModuleRegistrar? _debugCommands;
    // The one loading screen, kept across session replacement: slow work the Host or its session accepts is
    // acknowledged on it at once and run one phase per admitted update.
    private readonly LoadingScreen _loading = new();
    private double _hostElapsedSeconds = 1d / 60d;
    private ResolvedCompositionIdentity? _compositionIdentity;
    private bool _started;
    private bool _shutdown;
    private ProductMode _mode = ProductMode.Playing;

    private ResolvedGameComposition Composition => _composition ?? throw NoGame();
    private IGameRuleset Ruleset => _ruleset ?? throw NoGame();
    private ResolvedCompositionIdentity CompositionIdentity => _compositionIdentity ?? throw NoGame();
    private static InvalidOperationException NoGame() => new("No game is composed: the product shows why its content cannot be played.");

    private ProductStateStore<string> BundleChoice => _bundleChoice ??= new ProductStateStore<string>(
        _context.Engine.Persistence,
        BundleChoiceScope,
        new JsonProductStateCodec<string>(WorldRpgSaveJsonContext.Default.String));

    /// <summary>
    /// Creates the product under the bundle the launch names (<see cref="HostDefaults.LaunchBundleVariable"/>), or else
    /// the one the player last chose, or else the default.
    /// </summary>
    public WorldRpgProduct(ProductCreateContext context)
        : this(context, HostDefaults.LaunchBundle ?? HostDefaults.DefaultBundle, ruleset: null, launchNamed: HostDefaults.LaunchBundle is not null)
    {
    }

    /// <summary>Creates a product through the same selected-bundle seam with an explicit compiled ruleset.</summary>
    public WorldRpgProduct(ProductCreateContext context, IGameRuleset ruleset, GameBundleId bundle)
        : this(context, bundle, ruleset, launchNamed: false)
    {
    }

    private WorldRpgProduct(ProductCreateContext context, GameBundleId bundle, IGameRuleset? ruleset, bool launchNamed)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _explicitRuleset = ruleset;
        _startBundle = bundle;
        _launchNamed = launchNamed;
        // Each change of the loading screen is published by whichever session is current then: a new game or a
        // load replaces the session part-way through its work.
        _session = OpenGame(bundle);
    }

    /// <summary>
    /// Opens the installed containers and composes the game, or, when that cannot be done, the ruleset's unavailable
    /// session that says why; either is published before it is returned.
    /// </summary>
    private IGameSession OpenGame(GameBundleId bundle)
    {
        ProductCreateContext context = _context;
        IGameRuleset? ruleset = _explicitRuleset;
        // The containers the ruleset's games read are opened before any game is composed, so a pack they carry
        // resolves like one of the product's own and a container that cannot be read is named on the entry screen.
        IInstalledContentRuleset? installedRuleset = InstalledContentRuleset(ruleset);
        (_installed, List<string> problems) = OpenInstalled(context, installedRuleset);
        (ResolvedGameComposition, IGameRuleset)? selection = null;
        try
        {
            // A bundle the launch names starts the product; otherwise the one the player last chose does when it still
            // composes, and otherwise the default, the entry screen saying why the remembered one was set aside.
            selection = (_launchNamed ? null : RememberedSelection()) ?? ResolveSelection(context, ruleset, bundle, _installed);
        }
        catch (InvalidOperationException error) when (installedRuleset is not null)
        {
            // A container that could not be opened already names why nothing composes; otherwise the
            // composition's own findings do.
            if (problems.Count == 0) problems.Add($"No game can be composed: {error.Message} {NextStep(installedRuleset.InstalledContent.First(requirement => requirement.Required))}");
        }
        catch (Exception error) when (installedRuleset is not null && Unreadable(installedRuleset, error) is { } problem)
        {
            problems.Add(problem);
        }

        if (installedRuleset is not null && selection is not null)
            foreach (InstalledContent installed in _installed)
            {
                InstalledContentRequirement requirement = installedRuleset.InstalledContent.First(candidate => candidate.Name == installed.Name);
                string? stale;
                try { stale = installedRuleset.CheckInstalledContent(installed); }
                catch (Exception error) when (Unreadable(installedRuleset, error) is { } problem) { problems.Add(problem); continue; }
                if (stale is null) continue;
                // Under the development loop the importer and the product are built from the same tree, so
                // stale data is a warning to import again and play continues; a release refuses it.
                if (HostBuild.DevelopmentLoop) _bundleNotice = $"{stale} Play continues under the development loop. {NextStep(requirement)}";
                else problems.Add($"{stale} {NextStep(requirement)}");
            }

        if (problems.Count == 0)
        {
            (ResolvedGameComposition composition, IGameRuleset selected) = selection ?? throw new InvalidOperationException("No game was composed.");
            if (StartGame(composition, selected, installedRuleset, problems) is { } session) return session;
        }

        // A container read fails only once the game starts reading it, so a session that met a damaged one
        // while it was created is set aside like a game that never composed. The required container's import,
        // when the ruleset declares one, is offered there.
        IGameSession unavailable = installedRuleset!.CreateUnavailableSession(new GameUnavailableContext(context.Engine, problems,
            installedRuleset.InstalledContent.FirstOrDefault(requirement => requirement.Required && requirement.Import is not null)));
        OfferQuit(unavailable);
        try { unavailable.PublishInitial(); }
        catch { unavailable.Dispose(); DisposeInstalled(); throw; }
        return unavailable;
    }

    /// <summary>
    /// Creates and publishes the composed game's session, or returns null when a container it read turned out to
    /// be damaged, with that problem added: the product then shows why rather than failing to start.
    /// </summary>
    private IGameSession? StartGame(ResolvedGameComposition composition, IGameRuleset selected, IInstalledContentRuleset? installedRuleset, List<string> problems)
    {
        _composition = composition;
        _ruleset = selected;
        _compositionIdentity = composition.Identity;
        IGameSession? session = null;
        try
        {
            session = _session = selected.CreateSession(SessionContext(composition));
            RefreshSaveSlots();
            OfferBundles(session);
            OfferQuit(session);
            session.PublishInitial();
            return session;
        }
        catch (Exception error) when (installedRuleset is not null && Unreadable(installedRuleset, error) is { } problem)
        {
            session?.Dispose();
            _session = null!;
            _composition = null;
            _ruleset = null;
            _compositionIdentity = null;
            problems.Add(problem);
            return null;
        }
        catch
        {
            session?.Dispose();
            DisposeInstalled();
            throw;
        }
    }

    /// <summary>The ruleset seam that names the containers to open: the explicit ruleset's, or the built-in rulesets'.</summary>
    private static IInstalledContentRuleset? InstalledContentRuleset(IGameRuleset? ruleset) =>
        ruleset is null ? BuiltInRulesets.InstalledContent : ruleset as IInstalledContentRuleset;

    /// <summary>
    /// Opens every container the ruleset reads, beside the product: the problems are the required containers
    /// that are absent or cannot be read, each with the step that produces it. An optional container that is
    /// absent is left out; one that is present but unreadable is a problem, since it was meant to be read.
    /// </summary>
    private static (IReadOnlyList<InstalledContent> Installed, List<string> Problems) OpenInstalled(ProductCreateContext context, IInstalledContentRuleset? ruleset)
    {
        List<InstalledContent> installed = [];
        List<string> problems = [];
        foreach (InstalledContentRequirement requirement in ruleset?.InstalledContent ?? [])
        {
            try
            {
                installed.Add(new InstalledContent(requirement.Name, context.Content.OpenContainer(requirement.Name)));
            }
            catch (EngineCallException error)
            {
                bool absent = error.Diagnostics.ToArray().Any(diagnostic => diagnostic.Code == "PRODUCT_SOURCE_IO");
                if (absent && !requirement.Required) continue;
                problems.Add(absent
                    ? $"{Capitalized(requirement.Title)} is not imported ({error.Message}). {NextStep(requirement)}"
                    : Damaged(requirement, error));
            }
        }

        return (installed, problems);
    }

    /// <summary>
    /// The problem a container read failure states, or null when the failure is not one: the Engine checks a
    /// container's header and inventory when it is opened and each entry's bytes when they are read, so a damaged
    /// entry is found by whichever startup read reaches it first. The container is the one the failure names.
    /// </summary>
    private static string? Unreadable(IInstalledContentRuleset ruleset, Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is not EngineCallException call || !call.Diagnostics.ToArray().Any(diagnostic => diagnostic.Code.StartsWith("PRODUCT_CONTAINER_", StringComparison.Ordinal)))
                continue;
            InstalledContentRequirement requirement = ruleset.InstalledContent.FirstOrDefault(candidate => call.Message.Contains(candidate.Name, StringComparison.Ordinal))
                ?? ruleset.InstalledContent.First(candidate => candidate.Required);
            return Damaged(requirement, call);
        }

        return null;
    }

    private static string Damaged(InstalledContentRequirement requirement, EngineCallException error) =>
        $"{Capitalized(requirement.Title)} ({requirement.Name}) cannot be read, so it is damaged or incomplete: {error.Message}. Import it again. {NextStep(requirement)}";

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>What produces a container, worded for where the product runs.</summary>
    private static string NextStep(InstalledContentRequirement requirement) => HostBuild.DevelopmentLoop ? requirement.DevelopmentStep : requirement.ReleaseStep;

    private void DisposeInstalled()
    {
        foreach (InstalledContent installed in _installed) installed.Container.Dispose();
    }

    /// <summary>The context every session is created in: the Engine, its composition and the Host's loading screen.</summary>
    private GameSessionContext SessionContext(ResolvedGameComposition composition) => new(_context.Engine, composition, _loading);

    /// <summary>
    /// Keeps the Engine's debug catalogue and registers the current session's modules on it; each session installed
    /// later registers its own (<see cref="OfferDebugCommands"/>), since new game and load replace the session.
    /// </summary>
    public void RegisterDebugCommands(IDebugCommandModuleRegistrar registrar)
    {
        _debugCommands = registrar;
        OfferDebugCommands();
    }

    /// <summary>
    /// Registers what the current session offers on the debug catalogue, once the Engine has handed one over. A later
    /// registration replaces the instance of its type, and nothing unregisters, so each session offers every module type:
    /// the one session that offers none, the unavailable screen's, is installed only before the catalogue exists or in
    /// place of another unavailable session, never after a game. A module the catalogue does not take is a warning
    /// naming it, since its commands are then missing.
    /// </summary>
    private void OfferDebugCommands()
    {
        if (_debugCommands is null) return;
        foreach (IDebugCommandModule module in _session.DebugCommands)
        {
            DebugCommandRegistrationResult registered = _debugCommands.Register(module);
            if (!registered.Succeeded)
                _context.Engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                    "worldrpg.host", "debug.module.refused",
                    $"The debug catalogue did not take {module.GetType().Name}, so its commands are unavailable: {registered.Message}", string.Empty));
        }
    }

    /// <summary>The mode the product runs its session under.</summary>
    public ProductMode Mode => _mode;

    /// <summary>What the loading screen shows while staged slow work runs, or null when nothing is loading.</summary>
    public LoadingFacts? Loading => _loading.Facts;

    /// <summary>
    /// Recent mode decisions, oldest first and capped at <see cref="ModeHistoryLimit"/>. The
    /// lifecycle methods the Engine calls return nothing, so a caller that needs to know why a
    /// transition did nothing reads the decision here.
    /// </summary>
    public IReadOnlyList<ProductModeChange> ModeHistory => _modeHistory;

    /// <summary>
    /// The session the product runs now, for the ruleset's tests that drive the Host and then read the game it
    /// runs: a new game is made by the title's session, not the ruleset, so only the Host knows it.
    /// </summary>
    internal IGameSession Session => _session;

    /// <summary>The remembered bundle's composition, or null when none is remembered or it no longer composes.</summary>
    private (ResolvedGameComposition, IGameRuleset)? RememberedSelection()
    {
        string? remembered;
        try
        {
            ProductStateLoad<string> loaded = BundleChoice.Load(BundleChoiceKey);
            remembered = loaded.Present ? loaded.State : null;
        }
        catch (Exception error)
        {
            _bundleNotice = $"The remembered game choice could not be read; the default is active: {error.Message}";
            return null;
        }
        if (string.IsNullOrWhiteSpace(remembered)) return null;
        try
        {
            return ResolveSelection(_context, _explicitRuleset, new GameBundleId(remembered), _installed);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            _bundleNotice = $"The remembered game '{remembered}' is unavailable; the default is active.";
            return null;
        }
    }

    /// <summary>
    /// The bundles a player may choose: every admitted bundle for a ruleset this product composes that
    /// resolves. Content does not change while the product runs.
    /// </summary>
    private IReadOnlyList<GameBundleSummary> BundleOptions() => _bundleOptions ??= [.. GameCompositionResolver.ListBundles(_context.Content)
        .Where(option => _explicitRuleset is null ? BuiltInRulesets.Composes(option.Ruleset) : option.Ruleset == _explicitRuleset.Id)
        .Where(option => GameCompositionResolver.Resolve(_context.Content, option.Id, _installed).IsResolved)];

    /// <summary>Tells a session that presents the entry screen's bundle choice what it may offer.</summary>
    private void OfferBundles(IGameSession session)
    {
        if (session is not IGameBundleChoiceSession choosing) return;
        choosing.ReportBundles(new GameBundleChoices(Composition.Bundle.Id, BundleOptions()));
    }

    /// <summary>
    /// Tells a session that presents Quit whether the product can quit, which only one with its own window can, and that
    /// the game it starts with is kept: begun, loaded or the title, nothing has changed since.
    /// </summary>
    private void OfferQuit(IGameSession session)
    {
        if (session is not IQuitRequestingGameSession quitting) return;
        quitting.ReportQuitAvailable(_context.Engine.Host.Read().ExitAvailable);
        quitting.ReportKept();
    }

    /// <summary>
    /// Ends the product as closing its window does, when the player quit from the game's menus; true when it is ending.
    /// The session has asked the player to confirm a game changed since it was kept. Where there is no window to close,
    /// Quit was never offered, and a quit asked anyway is dropped.
    /// </summary>
    private bool HonorQuitRequest()
    {
        if (_session is not IQuitRequestingGameSession quitting || !quitting.TakeQuitRequest()
            || !_context.Engine.Host.Read().ExitAvailable) return false;
        if (_session is IAutosavingGameSession saving && saving.TakeQuittingSave() is { } last)
        {
            _quitting = true;
            BeginAutosave(saving, last, closes: true);
            return true;
        }
        _context.Engine.Host.RequestExit();
        return true;
    }

    /// <summary>
    /// Tells the entry screen why a remembered game was set aside. It is reported once the entry screen is
    /// up, because entering a mode is free to reset what the session was showing before it.
    /// </summary>
    private void ReportBundleNotice()
    {
        if (_bundleNotice is not { } notice || _session is not IGameBundleChoiceSession choosing) return;
        choosing.ReportBundleOutcome(notice);
        _bundleNotice = null;
    }

    /// <summary>
    /// Switches to the game bundle the player chose at the entry screen when they start a game under it: the chosen
    /// bundle is resolved, a fresh entry-screen session replaces the running one under it, the choice is remembered
    /// for the next start, and the start the player pressed is left for <see cref="TakeBundleStart"/> to do there.
    /// </summary>
    private void HonorBundleRequest()
    {
        if (_session is not IGameBundleChoiceSession choosing || choosing.TakeBundleRequest() is not { } request) return;
        if (_mode != ProductMode.Title)
        {
            choosing.ReportBundleOutcome("The game can be changed only from the title screen.");
            return;
        }
        GameBundleId requested = request.Bundle;
        if (requested == Composition.Bundle.Id)
        {
            _bundleStart = request.Start;
            return;
        }
        if (!BundleOptions().Any(option => option.Id == requested))
        {
            choosing.ReportBundleOutcome($"The game '{requested.Value}' is not available.");
            return;
        }
        string title = BundleOptions().First(option => option.Id == requested).Title;
        (ResolvedGameComposition Composition, IGameRuleset Selected, IGameSession Session)? opened = null;
        // Composing the chosen game builds its whole session, so the choice is acknowledged on the loading screen
        // and the game is read and opened on the updates after. A game that cannot open leaves this one running.
        OpenLoading($"Opening {title}", [
            new($"Reading {title}", () =>
            {
                (ResolvedGameComposition composition, IGameRuleset selected) = ResolveSelection(_context, _explicitRuleset, requested, _installed);
                YieldToReplacement();
                opened = (composition, selected, selected.CreateSession(SessionContext(composition)));
            }),
            new("Opening the title", () =>
            {
                AdoptBundle(requested, opened!.Value);
                _bundleStart = request.Start;
            }),
        ], failed =>
        {
            // Until the chosen game is adopted the one that asked still runs. After, it is retired, and the chosen game
            // runs and hears what failed.
            if (ReferenceEquals(_session, choosing))
            {
                opened?.Session.Dispose();
                choosing.ReportBundleOutcome($"The game '{title}' could not be opened: {failed.Why.Message}");
            }
            else (_session as IGameBundleChoiceSession)?.ReportBundleOutcome(failed.Why.Message);
        });
    }

    /// <summary>
    /// The start the player pressed under a chosen game, or a defeat's New game, once the fresh session runs: taken once,
    /// after its loading.
    /// </summary>
    private GameBundleStart? TakeBundleStart()
    {
        GameBundleStart? start = _bundleStart;
        _bundleStart = null;
        return start;
    }

    /// <summary>
    /// Opens the game again once the entry screen's import installed its container: the unavailable session and the
    /// containers opened at start are let go, and the game is composed as at create, still at the entry screen.
    /// True when the session was replaced, so nothing else reads the one that asked.
    /// </summary>
    private bool HonorInstalledContentReopen()
    {
        if (_session is not IInstalledContentImportSession importing || !importing.TakeReopenRequest()) return false;
        _session.Dispose();
        DisposeInstalled();
        _installed = [];
        (_composition, _ruleset, _compositionIdentity) = (null, null, null);
        _session = OpenGame(_startBundle);
        OfferDebugCommands();
        if (_session is IModeAwareGameSession aware) aware.ApplyProductMode(_mode);
        Record(new(_mode, _mode, ProductModeChangeOutcome.AlreadyInMode, "the entry screen imported the content the game reads"));
        ReportBundleNotice();
        return true;
    }

    /// <summary>Makes the chosen game's opened session the running one and remembers the choice.</summary>
    private void AdoptBundle(GameBundleId requested, (ResolvedGameComposition Composition, IGameRuleset Selected, IGameSession Session) opened)
    {
        (ResolvedGameComposition? previousComposition, IGameRuleset? previousRuleset, ResolvedCompositionIdentity? previousIdentity) = (_composition, _ruleset, _compositionIdentity);
        (_composition, _ruleset, _compositionIdentity) = (opened.Composition, opened.Selected, opened.Composition.Identity);
        try
        {
            ReplaceSession(opened.Session, ProductMode.Title, $"the entry screen chose the game '{requested.Value}'");
        }
        catch when (!ReferenceEquals(_session, opened.Session))
        {
            (_composition, _ruleset, _compositionIdentity) = (previousComposition, previousRuleset, previousIdentity);
            throw;
        }
        try
        {
            PersistenceSaveReceipt receipt = BundleChoice.Save(BundleChoiceKey, requested.Value, PersistenceRevisionGuard.Any);
            if (receipt.Outcome != PersistenceSaveOutcome.Saved && _session is IGameBundleChoiceSession current)
                current.ReportBundleOutcome($"The game is active but will not be remembered: persistence returned {receipt.Outcome}.");
        }
        catch (Exception error)
        {
            if (_session is IGameBundleChoiceSession current) current.ReportBundleOutcome($"The game is active but will not be remembered: {error.Message}");
        }
    }

    private static (ResolvedGameComposition Composition, IGameRuleset Selected) ResolveSelection(ProductCreateContext context, IGameRuleset? ruleset, GameBundleId bundle,
        IReadOnlyList<InstalledContent> installed)
    {
        ResolvedGameComposition composition = GameCompositionResolver.Resolve(context.Content, bundle, installed).RequireComposition();
        IGameRuleset selected = ruleset ?? BuiltInRulesets.Resolve(composition.Ruleset);
        if (selected.Id != composition.Ruleset)
            throw new InvalidOperationException($"Selected ruleset '{selected.Id.Value}' does not match bundle ruleset '{composition.Ruleset.Value}'.");
        return (composition, selected);
    }

    /// <summary>
    /// Starts the product at its entry screen, which is the mode a run begins in.
    /// </summary>
    /// <remarks>
    /// The world does not start here: the session holds input and time while the entry screen is up, so
    /// this tells it which mode it is starting in and exposes that as a projection. The mode change is the
    /// publication - telling the session and then asking it to publish again would expose two UI
    /// projections for one Start, which is one more than the Engine's own product exercise holds a product
    /// to.
    /// <para>
    /// The Engine calls this once through the generated product exports, so the entry screen is what a
    /// client sees before anything has happened in the world.
    /// </para>
    /// </remarks>
    public void Start()
    {
        if (_shutdown || _started) return;
        _started = true;
        Apply(ProductMode.Title, "the product started at its entry screen");
        ReportBundleNotice();
    }

    /// <summary>
    /// Leaves the entry screen for ordinary play, which is the product's own decision to make.
    /// </summary>
    /// <remarks>
    /// A client asks by sending the semantic action the Engine delivers, which <see cref="Update"/>
    /// answers; this is the same transition for a caller that already holds the product, such as the
    /// launcher or a test. Asking while the product is not at its entry screen is refused and recorded
    /// rather than silently ignored.
    /// </remarks>
    public ProductModeChange Begin()
    {
        if (_mode != ProductMode.Title)
            return Apply(ProductMode.Playing, "the entry screen asked for ordinary play", closesEntryScreen: true);

        ProductModeChange? began = null;
        if (NewGamePhases(change => began = change, staged: false) is { } phases)
        {
            try
            {
                RunNow(phases);
            }
            catch (ArgumentException error)
            {
                return Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, error.Message));
            }
            return began!;
        }

        // A new game begins with a character; asking before there is one opens its creation.
        if (_session is ICharacterCreationSession { RequiresCharacterInitialization: true } creation)
        {
            creation.OpenCharacterCreation();
            return Record(new(_mode, _mode, ProductModeChangeOutcome.AlreadyInMode, "the entry screen opened character creation"));
        }
        return StartEntry();
    }

    /// <summary>
    /// The entry screen's Begin as it arrives in an update: a new game is slow (its whole world is built), so it
    /// is acknowledged on the loading screen and built on the updates after; any other Begin is decided now.
    /// </summary>
    private void BeginFromEntryScreen()
    {
        if (NewGamePhases(_ => { }, staged: true) is not { } phases)
        {
            Begin();
            return;
        }
        OpenLoading("Starting a new game", phases, failed =>
        {
            // A character the ruleset cannot begin is refused, as a direct Begin refuses it; anything else
            // faults the update as it did before the work was staged.
            if (failed.Why is not ArgumentException) ExceptionDispatchInfo.Throw(failed.Why);
            Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, failed.Why.Message));
        });
    }

    /// <summary>
    /// The new game a committed character begins, as the loading screen's steps: the ruleset builds the world
    /// and its loadout, then the Host adopts it and starts the opening sequence. Null when Begin has no new game
    /// to build (not at the title, or no committed character yet).
    /// </summary>
    private IReadOnlyList<LoadingStep>? NewGamePhases(Action<ProductModeChange> began, bool staged)
    {
        if (_mode != ProductMode.Title
            || _session is not ICharacterCreationSession { RequiresCharacterInitialization: true, HasCommittedCharacter: true } creation)
            return null;
        IGameSession? created = null;
        return
        [
            new("Building the world", () =>
            {
                YieldToReplacement();
                created = creation.CreateNewGame();
            }),
            new("Entering the world", () =>
            {
                ReplaceSession(created!, ProductMode.Title, "the product initialized the committed character");
                began(StartEntry());
            }, staged ? AwaitArrival : null),
        ];
    }

    /// <summary>How far the session's arrival (its ground and drawn scene) has come, if it has any to wait for.</summary>
    private LoadingShare AwaitArrival()
    {
        LoadingShare share = _session is IArrivalSession arriving ? arriving.AwaitArrival(_hostElapsedSeconds) : LoadingShare.Over;
        if (share.Done) WarmUpSave();
        return share;
    }

    /// <summary>Starts the entry screen's opening sequence, or goes straight to play when the session has none.</summary>
    private ProductModeChange StartEntry()
    {
        if (_session is not IEntryScreenStartupSession startup)
            return Apply(ProductMode.Playing, "the entry screen asked for ordinary play", closesEntryScreen: true);

        return startup.StartEntry() switch
        {
            EntryScreenStartupResult.ReadyForPlay => Apply(ProductMode.Playing, "the entry screen completed its startup", closesEntryScreen: true),
            EntryScreenStartupResult.Waiting => Record(new(_mode, _mode, ProductModeChangeOutcome.AlreadyInMode, "the entry screen started its opening sequence")),
            EntryScreenStartupResult.Failed => Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, "the entry screen could not start its opening sequence")),
            _ => throw new InvalidOperationException("The entry screen returned an unknown startup result."),
        };
    }

    /// <summary>Republishes the current session projection when the Engine attaches a new presentation client.</summary>
    public void Attach()
    {
        if (_shutdown) return;
        RefreshSaveSlots();
        _session.PublishInitial();
    }

    /// <summary>Pauses ordinary play. A modal that owns input is cancelled by the pause.</summary>
    public void Pause() => Apply(ProductMode.Paused, "the host paused the product");

    /// <summary>Resumes ordinary play from a pause.</summary>
    public void Resume() => Apply(ProductMode.Playing, "the host resumed the product");

    /// <summary>Gives input to a modal interaction.</summary>
    public ProductModeChange EnterModal() => Apply(ProductMode.Modal, "the product opened a modal interaction");

    /// <summary>Returns input to ordinary play when a modal interaction ends.</summary>
    public ProductModeChange ExitModal() => Apply(ProductMode.Playing, "the product closed its modal interaction", closesModal: true);

    /// <summary>Marks the player dead. Death outranks a pause and an open modal.</summary>
    public ProductModeChange MarkDead() => Apply(ProductMode.Dead, "the ruleset reported the player dead");

    /// <summary>
    /// Replaces the running session with a fresh one from the same composition and returns to
    /// ordinary play. Held input does not survive the replacement, because the replacement starts
    /// with no input interpreter state to carry it.
    /// </summary>
    public void Restart()
    {
        if (RestartPhases() is { } phases) RunNow(phases);
    }

    /// <summary>
    /// Quits to the title: the running session retires and the entry screen owns the product again.
    /// A quit from the title is refused; quitting never deletes saves.
    /// </summary>
    public void QuitToTitle()
    {
        if (QuitToTitlePhases() is { } phases) RunNow(phases);
    }

    /// <summary>
    /// <see cref="Restart"/> as the loading screen's steps: the fresh session is built, then adopted. Null, with the
    /// refusal recorded, when there is nothing to restart.
    /// </summary>
    private IReadOnlyList<LoadingStep>? RestartPhases(Action? adopted = null)
    {
        // Replacing a session that has not begun would be the same run started twice, and it would put
        // the entry screen behind the world without the client having asked to leave it.
        if (RefusesReplacement("the entry screen leaves only for ordinary play; begin first")) return null;
        return ReplacementPhases("Building the world", "Entering the world", replacement =>
        {
            ReplaceSession(replacement, replacement is ICharacterCreationSession ? ProductMode.Title : ProductMode.Playing,
                "the product replaced its session");
            _started = true;
            adopted?.Invoke();
        });
    }

    /// <summary>
    /// <see cref="QuitToTitle"/> as the loading screen's steps: the title's session is built, then the running one
    /// retires for it. Null, with the refusal recorded, when the product is already at the title.
    /// </summary>
    private IReadOnlyList<LoadingStep>? QuitToTitlePhases(Action? adopted = null)
    {
        if (RefusesReplacement("the product is already at the title")) return null;
        return ReplacementPhases("Opening the title", "Leaving the world", replacement =>
        {
            ReplaceSession(replacement, ProductMode.Title, "the product quit to the title");
            adopted?.Invoke();
        });
    }

    /// <summary>Records why the running session cannot be replaced now: the product is shut down, or at its title.</summary>
    private bool RefusesReplacement(string atTitle)
    {
        string? refusal = _shutdown ? "the product is shut down" : _mode == ProductMode.Title ? atTitle : null;
        if (refusal is not null) Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, refusal));
        return refusal is not null;
    }

    /// <summary>
    /// A fresh session from the same composition in two steps: building it (<paramref name="building"/>), then
    /// adopting it in place of the running one, which retires (<paramref name="adopting"/>).
    /// </summary>
    private IReadOnlyList<LoadingStep> ReplacementPhases(string building, string adopting, Action<IGameSession> adopt)
    {
        IGameSession? replacement = null;
        return
        [
            new(building, () =>
            {
                YieldToReplacement();
                replacement = Ruleset.CreateSession(SessionContext(Composition));
            }),
            new(adopting, () => adopt(replacement!)),
        ];
    }

    /// <summary>
    /// Asks the running session to let go of the Engine state bound to its presentation objects before a replacement
    /// is built, since the replacement publishes those objects while it still runs. A replacement that then fails
    /// leaves it running without that state.
    /// </summary>
    private void YieldToReplacement() => (_session as IPresentationYieldingSession)?.YieldPresentation();

    /// <summary>
    /// The one session replacement: the replacement publishes,
    /// then becomes the running session, the previous one is retired, and the product enters
    /// <paramref name="mode"/>. A replacement that cannot publish is disposed and the running session
    /// stays. Past that the replacement is the running session for good: the one before it is disposed, whatever
    /// its disposal reports, and nothing may call it or put it back. The replacement is always the decision,
    /// but the mode only moved if it was not already <paramref name="mode"/>: the recorded outcome answers the
    /// mode question, not the session one.
    /// </summary>
    private void ReplaceSession(IGameSession replacement, ProductMode mode, string reason)
    {
        try
        {
            OfferBundles(replacement);
            OfferQuit(replacement);
        }
        catch
        {
            replacement.Dispose();
            throw;
        }

        // The sessions share one camera view: the old one lets go of its sky, backdrop and weather before the new
        // one puts up its own, or a game that starts outdoors loses them to the title session it replaced.
        IGameSession previous = _session;
        _session = replacement;
        OfferDebugCommands();
        try
        {
            previous.Dispose();
        }
        catch (Exception error)
        {
            _context.Engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                "worldrpg.host", "session.retire.failed",
                $"The session that was replaced did not let go of everything it held; the one that replaced it runs: {error}", string.Empty));
        }
        // Between two games nobody plays, so what the saves of the last one replaced can go.
        if (_saving is null) _saveSlots?.Tidy();
        replacement.PublishInitial();
        ProductMode from = _mode;
        _mode = mode;
        if (_session is IModeAwareGameSession aware) aware.ApplyProductMode(mode);
        Record(new(from, mode, from == mode ? ProductModeChangeOutcome.AlreadyInMode : ProductModeChangeOutcome.Applied, reason));
    }

    public void Shutdown()
    {
        if (_shutdown) return;
        try
        {
            _saveSlots?.Finish();
            _saving = null;
            SaveOnClosing();
            _saveSlots?.Tidy();
        }
        catch (Exception error) when (error is InvalidOperationException or PersistenceStorageException or EngineCallException) { ReportSaveFailure(error.Message); }
        _session.Dispose();
        _saveSlots?.Dispose();
        _bundleChoice?.Dispose();
        DisposeInstalled();
        _shutdown = true;
    }

    public void Dispose() => Shutdown();

    public ProductUpdateResult Update(ProductUpdate update)
    {
        // A pause admits no update at all, so neither input nor world time reaches the session.
        // A modal or a death still forwards the update, because the presentation that shows them
        // has to keep publishing; the session decides what the mode means for its own world.
        if (!_started || _shutdown) return ProductUpdateResult.None;
        FollowSave();
        // Nothing goes on between the last save and the end.
        if (_quitting) return ProductUpdateResult.None;
        if (_mode == ProductMode.Paused) return ProductUpdateResult.None;
        if (double.IsFinite(update.Facts.HostElapsedSeconds) && update.Facts.HostElapsedSeconds >= 0d)
            _hostElapsedSeconds = update.Facts.HostElapsedSeconds;
        // Staged slow work takes the whole update: the session neither steps nor reads input until it is done.
        if (_loading.IsOpen)
        {
            foreach (ProductInputEvent ev in update.Input)
                if (LoadingPage.Asks(ev) && _loading.GoOn())
                {
                    (_session as IArrivalSession)?.LeaveArrival();
                    PublishLoading();
                    return ProductUpdateResult.None;
                }
        }
        bool wasLoading = _loading.IsOpen;
        if (_loading.Update())
        {
            PublishLoading();
            return ProductUpdateResult.None;
        }
        if (wasLoading) PublishLoading();
        bool begin = _mode == ProductMode.Title
            && _session is IEntryScreenSession entry
            && entry.RequestsBegin(update.Input);

        // Settle what the session asked for before it runs again: a resumed save whose player is
        // already dead asks for death on the first look, and that must land before the world takes
        // a step rather than after it.
        AdoptSessionRequest();
        _brokeDown = true;
        ProductUpdateResult result = _session.Update(update);
        _brokeDown = false;
        if (HonorInstalledContentReopen()) return result;
        AdoptSessionRequest();
        if (_saving is null && _session is IAutosavingGameSession autosaving && autosaving.TakeAutosave() is { } taken) BeginAutosave(autosaving, taken);
        // What reads or writes saves, or leaves the game one is being written of, waits until that is written.
        if (_saving is null) HonorPlayerDefeatOutcomeRequests();
        if (_saving is null) HonorSaveRequests();
        HonorBundleRequest();
        if (_saving is null && HonorQuitRequest()) return result;

        // The entry screen's own action leaves that mode after the session has run, not before: the
        // session is still in the entry-screen mode for that update, so it interprets no gameplay input
        // and takes no world step, and the action it cannot use is dropped by the same gate every other
        // action is. Applying the mode first would put the session into ordinary play in time to act on
        // the very slice that only asked for play, and to report the request it cannot interpret as an
        // unrecognized action. The transition publishes the presentation it changed.
        // A start pressed under a game chosen at the entry screen is made by that game's session once it runs, as its own
        // Begin or Create character would be; the Host then begins when the session says it may.
        bool chosenBegins = TakeBundleStart() is { } chosen && _session is IGameBundleChoiceSession choosing && choosing.StartChosen(chosen);
        if (begin || chosenBegins) BeginFromEntryScreen();
        if (_mode == ProductMode.Title
            && _session is IEntryScreenStartupSession startup
            && startup.TakeEntryReadyForPlay())
        {
            Apply(ProductMode.Playing, "the entry screen completed its opening sequence", closesEntryScreen: true);
        }
        return result;
    }

    /// <summary>
    /// Applies a mode the ruleset asked for. The session asks because it can open an interaction
    /// the product cannot see; the product still decides, so a refused request leaves the mode
    /// where it was and says so in <see cref="ModeHistory"/>.
    /// </summary>
    private void AdoptSessionRequest()
    {
        if (_session is not IModeAwareGameSession aware || aware.PendingModeRequest is not { } requested) return;
        Apply(requested, "the ruleset asked for this mode", closesModal: aware.PendingModeRequestClosesModal);
    }

    /// <summary>
    /// Honors ordinary named save-slot requests. The catalog owns every menu save/load payload;
    /// explicit public store methods remain available for startup and focused callers, never as a
    /// second player-facing menu path.
    /// </summary>
    private void HonorSaveRequests()
    {
        if (_session is not ISaveRequestingGameSession requesting) return;
        if (requesting.TakeSaveSlotRequest() is not { } slotRequest) return;
        if (_mode == ProductMode.Dead)
        {
            requesting.ReportSaveOutcome("Save choices are unavailable after defeat.");
            return;
        }
        HonorSaveSlotRequest(requesting, slotRequest);
    }

    /// <summary>
    /// Routes the ruleset-neutral choices exposed by a defeated session. The session recognizes
    /// Daggerfall's action payload; this Host only decides how a requested replacement or named
    /// save operation is carried out. A defeat choice is valid only while the product owns Dead,
    /// so a stale held action cannot replace a newly adopted session.
    /// </summary>
    private void HonorPlayerDefeatOutcomeRequests()
    {
        if (_session is not IPlayerDefeatOutcomeSession requesting
            || requesting.TakePlayerDefeatOutcomeRequest() is not { } request)
            return;

        if (_mode != ProductMode.Dead)
        {
            requesting.ReportPlayerDefeatOutcome("The defeat choices are no longer available.");
            return;
        }

        switch (request.Outcome)
        {
            // Both build a whole session and retire the defeated one, so the choice is acknowledged on the loading
            // screen in this update and carried out on the updates after. A fresh session that opens at the entry
            // screen is begun at once, as its Begin would be: the game the player is in starts again (a quick-entry
            // game straight into play, any other at character creation) rather than leaving them at the title.
            case PlayerDefeatOutcome.NewGame:
                StageReplacement("Starting a new game", RestartPhases(() =>
                {
                    if (_mode == ProductMode.Title) _bundleStart = GameBundleStart.Begin;
                }));
                return;
            case PlayerDefeatOutcome.Load:
                if (string.IsNullOrWhiteSpace(request.SaveKey))
                {
                    requesting.ReportPlayerDefeatOutcome("Choose a saved game to load.");
                    return;
                }
                if (_session is ISaveRequestingGameSession saveRequesting)
                {
                    HonorSaveSlotRequest(saveRequesting, new(SaveSlotOperation.Load, request.SaveKey));
                    return;
                }
                requesting.ReportPlayerDefeatOutcome("Load failed: the selected ruleset does not support save slots.");
                return;
            case PlayerDefeatOutcome.QuitToTitle:
                StageReplacement("Returning to the title", QuitToTitlePhases(() =>
                    (_session as IPlayerDefeatOutcomeSession)?.ReportPlayerDefeatOutcome("Returned to the title.")));
                return;
            default:
                requesting.ReportPlayerDefeatOutcome("The defeat choice was not recognized.");
                return;
        }
    }

    /// <summary>
    /// Puts a session replacement on the loading screen; a refused one (null steps) was already recorded. A step
    /// that throws faults the update, as the replacement did before it was staged.
    /// </summary>
    private void StageReplacement(string title, IReadOnlyList<LoadingStep>? steps)
    {
        if (steps is not null) OpenLoading(title, steps, failed => ExceptionDispatchInfo.Throw(failed.Why));
    }

    private void OpenLoading(string title, IReadOnlyList<LoadingStep> steps, Action<LoadingFailure> failed)
    {
        if (_loading.Open(title, steps, failed)) PublishLoading();
    }

    private void PublishLoading() => (_session as ILoadingScreenSession)?.PublishLoading();

    private static void RunNow(IReadOnlyList<LoadingStep> steps)
    {
        foreach (LoadingStep step in steps)
        {
            step.Do();
            if (step.Waits?.Invoke() is { Done: false })
                throw new InvalidOperationException($"'{step.Says}' handed off work that needs later updates; stage it on a loading screen.");
        }
    }

    private void HonorSaveSlotRequest(ISaveRequestingGameSession requesting, SaveSlotRequest request)
    {
        try
        {
            switch (request.Operation)
            {
                case SaveSlotOperation.List:
                    RefreshSaveSlots(requesting);
                    return;
                case SaveSlotOperation.Save:
                    SaveNamedSlot(requesting, request);
                    return;
                case SaveSlotOperation.QuickSave:
                    QuickSave(requesting);
                    return;
                case SaveSlotOperation.QuickLoad:
                    if (!SaveSlots.List().Any(entry => string.Equals(entry.Key, QuickSaveKey, StringComparison.Ordinal)))
                    {
                        requesting.ReportSaveOutcome("There is no quick save to load.");
                        return;
                    }
                    LoadNamedSlot(requesting, QuickSaveKey);
                    return;
                case SaveSlotOperation.Load:
                    if (string.IsNullOrWhiteSpace(request.Key))
                    {
                        requesting.ReportSaveOutcome("Choose a save slot to load.");
                        return;
                    }
                    LoadNamedSlot(requesting, request.Key);
                    return;
                case SaveSlotOperation.Delete:
                    DeleteNamedSlot(requesting, request);
                    return;
                default:
                    requesting.ReportSaveOutcome("Save slot request was not recognized.");
                    return;
            }
        }
        catch (WorldRpgSaveFormatException error)
        {
            requesting.ReportSaveOutcome($"Save slots unavailable: {error.Message}");
            requesting.ReportSaveSlots([], error.Message);
        }
        catch (Exception error)
        {
            requesting.ReportSaveOutcome($"Save slot operation failed: {error.Message}");
        }
    }

    private void SaveNamedSlot(ISaveRequestingGameSession requesting, SaveSlotRequest request)
    {
        if (_shutdown) throw new ObjectDisposedException(nameof(WorldRpgProduct));
        if (_session is not ISaveableGameSession saveable)
        {
            requesting.ReportSaveOutcome("Save failed: the selected compiled ruleset does not support save capture.");
            return;
        }

        if (string.IsNullOrWhiteSpace(request.Label))
        {
            requesting.ReportSaveOutcome("Name the save slot before saving.");
            return;
        }

        IReadOnlyList<WorldRpgSaveSlotEntry> entries = SaveSlots.List();
        string key;
        if (string.IsNullOrWhiteSpace(request.Key))
        {
            key = NextSaveSlotKey(entries);
        }
        else
        {
            if (!entries.Any(entry => string.Equals(entry.Key, request.Key, StringComparison.Ordinal)))
            {
                requesting.ReportSaveOutcome("The selected save slot no longer exists. Refresh the list and try again.");
                RefreshSaveSlots(requesting);
                return;
            }
            if (IsAutomatic(request.Key))
            {
                requesting.ReportSaveOutcome("The game keeps that one for itself. Choose another slot, or a new one.");
                return;
            }
            if (!request.Confirm)
            {
                requesting.ReportSaveOutcome($"Confirm overwriting '{request.Key}'.");
                return;
            }
            key = request.Key;
        }

        BeginSave(key, request.Label.Trim(), saveable, entry => $"Saved '{entry.Label}' (revision {entry.Revision}).");
    }

    /// <summary>
    /// Takes a save of the running game and has it written off the update, saying <paramref name="saved"/> to the player
    /// once it is.
    /// </summary>
    private void BeginSave(string key, string label, ISaveableGameSession saveable, Func<WorldRpgSaveSlotEntry, string> saved)
    {
        SaveSlots.Begin(key, label, saveable.CaptureSave(), description: (saveable as ISaveDescribingGameSession)?.DescribeSave());
        _saving = (_session, entry =>
        {
            // One that failed takes back a quit asked while it was written: the player hears that the game is not
            // saved, and decides again.
            if (entry is null && _session is IQuitRequestingGameSession quitting)
            {
                _ = quitting.TakeQuitRequest();
                quitting.ReportNotKept();
            }
            (_session as ISaveRequestingGameSession)?.ReportSaveOutcome(entry is not null ? saved(entry)
                : "The game couldn't be saved. What was saved before is still there.");
        });
        (_session as IQuitRequestingGameSession)?.ReportKept();
        FollowSave();
    }

    /// <summary>
    /// Hears how the save being written has ended and tells the session it was taken from.
    /// </summary>
    private void FollowSave()
    {
        if (_saving is not { } saving || SaveSlots.Advance() is not { } ended) return;
        _saving = null;
        if (ended.Failure is { } failure) ReportSaveFailure(failure);
        if (!ReferenceEquals(_session, saving.Of)) return;
        saving.Ended(ended.Saved);
        RefreshSaveSlots();
    }

    /// <summary>Has a save the game took of itself written to the next of its own slots: a free one, else the oldest.</summary>
    /// <param name="closes">Whether the product closes once it is written.</param>
    private void BeginAutosave(IAutosavingGameSession session, SessionAutosave taken, bool closes = false)
    {
        try
        {
            if (taken.Payload is not { } payload) throw new InvalidOperationException($"The game could not be taken as it stands: {taken.Refusal}");
            string key = AutoSlots.Next([.. SaveSlots.List().OrderBy(entry => entry.SavedAtUtc).Select(entry => entry.Key)]);
            SaveSlots.Begin(key, taken.Label, payload, description: taken.Description);
        }
        catch (Exception error) when (error is InvalidOperationException or PersistenceStorageException or EngineCallException)
        {
            ReportSaveFailure(error.Message);
            Ended(null);
            return;
        }
        _saving = (_session, Ended);
        FollowSave();

        void Ended(WorldRpgSaveSlotEntry? entry)
        {
            session.ReportAutosave(written: entry is not null);
            if (entry is null)
            {
                // The game goes on, and a player who quits is asked first after all.
                _quitting = false;
                _ = (_session as IQuitRequestingGameSession)?.TakeQuitRequest();
            }
            else if (closes) _context.Engine.Host.RequestExit();
        }
    }

    /// <summary>
    /// The last save of a game whose window is closed under it, written in the call. A game that broke down, one still
    /// loading and one that cannot be saved as it stands get none.
    /// </summary>
    private void SaveOnClosing()
    {
        if (!_started || _quitting || _brokeDown || _loading.IsOpen || _session is not IAutosavingGameSession saving) return;
        try
        {
            if (saving.TakeQuittingSave() is not { } last) return;
            BeginAutosave(saving, last);
            SaveSlots.Finish();
        }
        catch (Exception error) { ReportSaveFailure(error.Message); }
    }

    private static bool IsAutomatic(string key) => AutoSlots.Names.Contains(key, StringComparer.Ordinal);

    private void ReportSaveFailure(string failure) =>
        _context.Engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
            "worldrpg.host", "save.write.failed", $"A save could not be written; the slots are as they were: {failure}", string.Empty));

    /// <summary>
    /// Takes one save of the game just entered and throws it away: the first one compiles everything a save of such a
    /// game runs through, which takes a good part of a second, and here the loading screen still stands.
    /// </summary>
    private void WarmUpSave()
    {
        if (ReferenceEquals(_warmedUp, _session) || _session is not ISaveableGameSession saveable) return;
        _warmedUp = _session;
        try { _ = saveable.CaptureSave(); }
        catch (Exception error)
        {
            _context.Engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                "worldrpg.host", "save.first.failed", $"The game just entered cannot be saved as it stands: {error}", string.Empty));
        }
    }

    /// <summary>Writes the current game into the one quick-save slot, replacing what it held.</summary>
    private void QuickSave(ISaveRequestingGameSession requesting)
    {
        if (_shutdown) throw new ObjectDisposedException(nameof(WorldRpgProduct));
        if (_session is not ISaveableGameSession saveable)
        {
            requesting.ReportSaveOutcome("Save failed: the selected compiled ruleset does not support save capture.");
            return;
        }

        BeginSave(QuickSaveKey, QuickSaveLabel, saveable, _ => "Quick saved.");
    }

    private void LoadNamedSlot(ISaveRequestingGameSession requesting, string key)
    {
        (RulesetSavePayload? payload, WorldRpgSlotLoadDiagnostic? diagnostic) = SaveSlots.LoadSlot(key, Composition.Ruleset.Value);
        if (diagnostic is not null)
        {
            requesting.ReportSaveOutcome($"Load failed: {diagnostic.Message}");
            RefreshSaveSlots(requesting);
            return;
        }

        LoadSavedGame(requesting, payload!);
    }

    private void DeleteNamedSlot(ISaveRequestingGameSession requesting, SaveSlotRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Key))
        {
            requesting.ReportSaveOutcome("Choose a save slot to delete.");
            return;
        }
        if (!request.Confirm)
        {
            requesting.ReportSaveOutcome($"Confirm deleting '{request.Key}'.");
            return;
        }

        string label = SaveSlots.List().FirstOrDefault(entry => string.Equals(entry.Key, request.Key, StringComparison.Ordinal))?.Label ?? request.Key;
        if (!SaveSlots.DeleteSlot(request.Key))
        {
            requesting.ReportSaveOutcome("The selected save slot no longer exists.");
            RefreshSaveSlots(requesting);
            return;
        }

        requesting.ReportSaveOutcome($"Deleted '{label}'.");
        RefreshSaveSlots(requesting);
    }

    private void RefreshSaveSlots(ISaveRequestingGameSession? requesting = null)
    {
        if (_session is not ISaveRequestingGameSession session) return;
        try
        {
            session.ReportSaveSlots(
                SaveSlots.List().Select(entry => new SaveSlotSummary(entry.Key, entry.Label, entry.SavedAtUtc, entry.Ruleset, entry.Description, IsAutomatic(entry.Key))).ToArray(),
                null);
        }
        catch (WorldRpgSaveFormatException error)
        {
            session.ReportSaveSlots([], error.Message);
            if (requesting is not null) requesting.ReportSaveOutcome($"Save slots unavailable: {error.Message}");
        }
    }

    private static string NextSaveSlotKey(IReadOnlyList<WorldRpgSaveSlotEntry> entries)
    {
        ulong ordinal = 1;
        while (entries.Any(entry => string.Equals(entry.Key, SaveSlotKey(ordinal), StringComparison.Ordinal))) ordinal++;
        return SaveSlotKey(ordinal);
    }

    /// <summary>The Host's slot naming: a new slot takes the first free ordinal.</summary>
    private static string SaveSlotKey(ulong ordinal) => $"slot-{ordinal}";

    private void LoadSavedGame(ISaveRequestingGameSession requesting, RulesetSavePayload payload)
    {
        if (payload.Ruleset != Composition.Ruleset)
        {
            requesting.ReportSaveOutcome("Load failed: the saved game is for a different ruleset.");
            return;
        }

        if (_ruleset is not ISaveableGameRuleset saveable)
        {
            requesting.ReportSaveOutcome("Load failed: the selected compiled ruleset does not support save resume.");
            return;
        }

        // Restoring builds the saved world, so the request is acknowledged on the loading screen and the save is
        // restored and adopted on the updates after. A save that fails to restore leaves this game running and says why.
        IGameSession? restored = null;
        OpenLoading("Loading the saved game", [
            new("Restoring the saved world", () =>
            {
                YieldToReplacement();
                restored = saveable.CreateSession(SessionContext(Composition), payload);
            }),
            new("Entering the world", () => AdoptLoadedGame(restored!), AwaitArrival),
        ], failed =>
        {
            // Until the restored game is adopted the one that asked still runs. After, it is retired, and what failed is
            // the arrival of the game that replaced it, which hears of it.
            if (ReferenceEquals(_session, requesting)) requesting.ReportSaveOutcome($"Load failed: {failed.Why.Message}");
            else (_session as ISaveRequestingGameSession)?.ReportSaveOutcome(failed.Why.Message);
        });
    }

    /// <summary>Makes a restored session the running one.</summary>
    private void AdoptLoadedGame(IGameSession replacement)
    {
        ReplaceSession(replacement, ProductMode.Playing, "the product loaded a saved game");
        _started = true;
        if (replacement is ISaveRequestingGameSession resumed) resumed.ReportSaveOutcome("Game loaded.");
        RefreshSaveSlots();
    }

    /// <summary>
    /// Applies one requested mode under the product's precedence, which is the whole table:
    /// death outranks an open modal, which outranks a pause; a pause cancels an open modal; a
    /// resume does not close one, because only the interaction that owns input ends it; a modal
    /// needs ordinary play, so a paused product must resume first; a modal or a death needs a
    /// session that can apply it; death is left only by a session replacement; the entry screen
    /// leaves only when the entry screen itself asks to, because it is the product's own gate rather
    /// than a state a caller can step over; and a request that names the current mode is already in
    /// it rather than an error.
    /// </summary>
    /// <param name="requested">The mode being asked for.</param>
    /// <param name="reason">Why, recorded in the history so a caller can see what was decided.</param>
    /// <param name="closesModal">Whether this is the interaction that owns input closing itself.</param>
    /// <param name="closesEntryScreen">
    /// Whether this is the entry screen's own request to begin. Every other route into ordinary play -
    /// a resume, a modal closing, a replacement - leaves the screen behind without the client having
    /// asked to, and reports an event that never happened: a resume of an unpaused product, a modal
    /// closed that was never open, a session resumed that never began.
    /// </param>
    private ProductModeChange Apply(ProductMode requested, string reason, bool closesModal = false, bool closesEntryScreen = false)
    {
        if (_shutdown) return Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, "the product is shut down"));
        if (!_started) return Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, "the product has not started"));
        if (requested == _mode) return Record(new(_mode, _mode, ProductModeChangeOutcome.AlreadyInMode, reason));
        if (_mode == ProductMode.Title && !closesEntryScreen)
        {
            // The entry screen owns the product until a client begins: a pause, a modal, a death, a
            // second entry screen, or any other route into ordinary play would each be a caller stepping
            // over the one decision the screen exists to represent.
            return Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, "the entry screen leaves only when the entry screen asks to; begin first"));
        }

        if (_mode == ProductMode.Dead)
        {
            return Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, "a dead player leaves that mode only by a session replacement, not by a mode change"));
        }

        if (requested == ProductMode.Modal && _mode == ProductMode.Paused)
        {
            // Opening an interaction the player cannot see would hide the pause they asked for.
            return Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, "a modal interaction needs ordinary play; resume the paused product first"));
        }

        if (requested is ProductMode.Modal or ProductMode.Dead && _session is not IModeAwareGameSession)
        {
            // This product holds a paused world by dropping updates itself, but a modal and a death
            // still forward one so the presentation keeps publishing. A session that cannot apply
            // the mode would interpret those updates as ordinary play, so entering the mode would
            // claim the world is held while it advances.
            return Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, "the running session cannot apply a mode; it does not implement IModeAwareGameSession"));
        }

        if (requested == ProductMode.Playing && _mode == ProductMode.Modal && !closesModal)
        {
            // Resuming is not closing: only the interaction that owns input ends it.
            return Record(new(_mode, _mode, ProductModeChangeOutcome.Refused, "a resume does not close a modal interaction; closing it is what returns to ordinary play"));
        }

        return Record(SetMode(requested, reason));
    }

    private ProductModeChange SetMode(ProductMode mode, string reason)
    {
        ProductMode from = _mode;
        _mode = mode;
        if (_session is IModeAwareGameSession aware) aware.ApplyProductMode(mode);
        return new(from, mode, ProductModeChangeOutcome.Applied, reason);
    }

    private ProductModeChange Record(ProductModeChange change)
    {
        // A session that keeps asking for a mode the product refuses would otherwise fill the
        // history with one identical line per update.
        if (_modeHistory.Count == 0 || _modeHistory[^1] != change)
        {
            _modeHistory.Add(change);
            if (_modeHistory.Count > ModeHistoryLimit) _modeHistory.RemoveAt(0);
        }

        return change;
    }
}

/// <summary>What one product mode decision did.</summary>
public enum ProductModeChangeOutcome
{
    /// <summary>The product entered the requested mode.</summary>
    Applied,

    /// <summary>The request named the mode the product already had.</summary>
    AlreadyInMode,

    /// <summary>Precedence refused the request; the product kept the mode it had.</summary>
    Refused,
}

/// <summary>
/// One product mode decision: where the product was, where the request pointed, what happened and
/// why. A change whose outcome is not <see cref="ProductModeChangeOutcome.Applied"/> changed nothing.
/// </summary>
public sealed record ProductModeChange(ProductMode From, ProductMode To, ProductModeChangeOutcome Outcome, string Reason)
{
    /// <summary>Whether the product entered a different mode.</summary>
    public bool Changed => Outcome == ProductModeChangeOutcome.Applied;
}
