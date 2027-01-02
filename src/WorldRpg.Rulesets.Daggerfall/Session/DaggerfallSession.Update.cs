using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Input;
using Rusty.Engine.Mechanics;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Ai;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Crime;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Guilds;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using WorldRpg.Rulesets.Daggerfall.Modules.Interaction;
using WorldRpg.Rulesets.Daggerfall.Modules.Loot;
using WorldRpg.Rulesets.Daggerfall.Modules.Transport;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using WorldRpg.Rulesets.Daggerfall.Travel;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The update order. <see cref="AdmittedUpdate"/> is every call one Engine-admitted update makes, in order;
/// <see cref="AdvanceCalendar"/> is every calendar consumer, in order, which rest, travel and quest time share
/// through <see cref="AdvanceElapsedTime"/> and <see cref="AdvanceQuestTime"/>; <see cref="SimulateStep"/> is every
/// call one of its fixed steps makes; <see cref="ResolveExhaustion"/> is what a collapse does across domains;
/// <see cref="RemoveCarriedQuestItems"/> is what a quest's end does to the items it lent; <see cref="Arrest"/>, <see cref="ChooseLegal"/>,
/// <see cref="BeginCourt"/>, <see cref="ApplyCourtSentence"/> and <see cref="ServePrison"/> are what the law's steps do; <see cref="ReconcileSummoningFoes"/>
/// is how a summoning's hostiles arrive; <see cref="PublishPresentation"/> is what the HUD and the world show of a moment, and <see cref="PublishInitial"/> what a client that attaches is first shown; <see cref="ApplyDeathMode"/> is what death does to the Dead screen, the camera and the player's sprite; <see cref="ExpireConjuredItems"/> is what a conjured item's last minute does;
/// <see cref="ApplyPlayerActs"/>, <see cref="ApplyDeferredPlayerActs"/> and <see cref="ReconcileTriggers"/> are the player's acts and the step's
/// one trigger request; <see cref="React"/>, <see cref="ReactToAttack"/> and <see cref="ApplyAttackImpacts"/> are who hears a fact, an attack and
/// the impacts; <see cref="CreateNewGame"/> is what a new game does; <see cref="ApplyProductMode"/> and <see cref="ApplyRelocation"/> are a mode
/// change and a relocation; <see cref="RetireDetachedActor"/> is a detached actor's retirement; and the site host's members are what a site's
/// arrival, rebase and departure do. Each line says the domain it belongs to. Order is behaviour: a call
/// moves only with a reason that names what it changes.
/// </summary>
internal sealed partial class DaggerfallSession
{
    public ProductUpdateResult Update(ProductUpdate update)
    {
        // Slow work the player asks for anywhere in this update (an act deferred behind an enemy hit included)
        // is acknowledged now and staged on the loading screen; this update's own publication carries it.
        _inAdmittedUpdate = true;
        try
        {
            return AdmittedUpdate(update);
        }
        finally
        {
            _inAdmittedUpdate = false;
        }
    }

    /// <summary>
    /// One admitted update. An exception that escapes here faults the lifecycle; the Engine reports it with
    /// its full text and stack, and a resume continues this same session, so nothing is torn down on the way
    /// out. Session resources are released by Dispose.
    /// </summary>
    private ProductUpdateResult AdmittedUpdate(ProductUpdate update)
    {
        ProductUpdateFacts facts = update.Facts;
        if (double.IsFinite(facts.HostElapsedSeconds) && facts.HostElapsedSeconds >= 0d)
            _lastHostElapsedSeconds = facts.HostElapsedSeconds;
        ReadOnlySpan<ProductInputEvent> input = update.Input;
        foreach (var appearance in _sites.Appearances) appearance.BeginAdmittedUpdate();         // Scene
        if (double.IsFinite(facts.FixedDeltaSeconds) && facts.FixedDeltaSeconds > 0)
        {
            float dt = (float)(facts.FixedDeltaSeconds * facts.AdmittedStepCount);
            _people?.Advance(dt);                                                                 // Developer
            _enemySplats?.Advance(dt);                                                            // Developer
        }
        _enemyBehavior.BeginAdmittedUpdate();                                                     // Actors
        InputRefusals.Age(facts.HostElapsedSeconds);                                              // Character

        // An update admits fixed steps only while the lifecycle runs; a held or paused one carries none.
        if (facts.LifecycleState == ProductLifecycleState.Running && double.IsFinite(facts.FixedDeltaSeconds)
            && facts.FixedDeltaSeconds > 0d && facts.FixedDeltaSeconds <= float.MaxValue)
        {
            float deltaSeconds = (float)facts.FixedDeltaSeconds;
            ProductUpdateState firstStep = new(deltaSeconds);
            // A mode that is not ordinary play interprets no gameplay input and advances no world
            // time. The modal's own semantic actions still apply, because a modal that cannot act is
            // not a modal; everything else - including the entry screen's own action, which the product
            // answers before this runs - is dropped and the presentation still publishes so the player
            // can see the mode they are in.
            _input.Consume(input, (float)facts.HostElapsedSeconds);                               // Character
            if (Options.Read()) ApplyOptions();                                                   // Session: the options' list, below
            Cinematics?.Poll();                                                                   // Scene
            _openingCinematics.Poll();                                                            // Scene
            if ((_openingCinematics.IsActive || Cinematics?.ActiveSource is not null)
                && DaggerfallCinematicPresentation.SkipPressed(input))                            // Scene
            {
                if (_openingCinematics.IsActive) _openingCinematics.Skip();                       // Scene
                else Cinematics?.Skip();                                                          // Scene
            }
            if (_mode == ProductMode.Playing) Infections.Poll(_openingCinematics.IsActive);       // Afflictions
            ReconcileSummoningFoes();                                                             // Session: the summoned hostiles' list, below
            // An arrival whose ground the Engine refused holds the world, like a held mode, until that ground is live
            // and the player stands on it: nothing would hold anyone up meanwhile.
            _groundless = _mode == ProductMode.Playing && !_exterior.RecoverArrivalGround();   // Exterior
            bool playing = _mode == ProductMode.Playing && !_groundless && !_arrivalUnseen && !Summoning.PendingOffer && State.Quests.PendingOffer is null && !Law.ModalOpen && Cinematics?.ActiveSource is null && DispelChoice.Pending is null && !IdentifyChoice.Open && CreateItemChoice.Pending is null;
            bool modal = _mode == ProductMode.Modal || Summoning.PendingOffer || State.Quests.PendingOffer is not null || Law.ModalOpen || DispelChoice.Pending is not null || IdentifyChoice.Open || CreateItemChoice.Pending is not null;
            DaggerfallUiPhases phase = _mode == ProductMode.Dead ? DaggerfallUiPhases.Dead
                : playing ? DaggerfallUiPhases.Playing
                : modal ? DaggerfallUiPhases.Modal
                : DaggerfallUiPhases.Held;
            DaggerfallUiInput ui = _dispatch.Take(input);                                         // UiProjection
            // The slice that opens an interaction admits no attack. Whichever order the Engine delivers
            // the keys in, swinging on the frame a container opens is an unintended attack.
            bool opensInteraction = playing && DaggerfallUiDispatch.OpensInteraction(ui);
            bool elapsedSubmitted = false;
            for (int index = 0; index < input.Length; index++)
                if (ui.IsUiAction(index))
                    _dispatch.Admit(ui.ActionAt(index), phase, firstStep, opensInteraction, ref elapsedSubmitted);   // UiProjection: each to its owner
                else if (phase != DaggerfallUiPhases.Dead)
                    WorldsUi.TryHandle(input[index]);                                                     // UiProjection: Worlds shared shells

            if (elapsedSubmitted || !playing || _interactions.HoldsWorldOpen)
            {
                // Explicit elapsed time already passed through the one calendar and its consumers, so the same
                // input slice must not also apply an ordinary realtime step or attack. A held mode's own line was
                // set when the mode was entered; an outcome an action set during this update stays on the line
                // rather than being overwritten by it. Reactions to modal-own actions (a loot take above) deliver
                // here rather than waiting for a playing step: the batch is stable and reentrant appends wait
                // for the next one.
                if (elapsedSubmitted) _playerTime.ClearWorldAction();                             // Time
                foreach (string act in DaggerfallInput.PressedActs(_input, firstStep.RequestedActions))
                    InputRefusals.Dropped(act, WorldHold(elapsedSubmitted, playing));            // Character
                _input.Neutralize();                                                              // Character
                _locomotion.Neutralize();                                                         // Character
                NeutralizeGuard();                                                                // Combat
                LooseItems.Release();                                                             // Items: a held world lets go of what is carried
                // The expedition map runs its own time over the held world, on this update's real seconds.
                if (!elapsedSubmitted && Expedition.Running) AdvanceExpedition(facts.HostElapsedSeconds);   // Session: the map's list
                // A death fades to black on the update's admitted steps, so held time films it frame by frame.
                if (_mode == ProductMode.Dead) AdvanceDeath(deltaSeconds * facts.AdmittedStepCount);    // Session: the death's fade, below
                // Its rain and snow fall on the same real seconds, for the list below to draw.
                _overland.Fall(pixel => LocalWeather.State.Conditions(Expedition.Policy.Climate(pixel)),
                    _tuning.Weather.Daylight(_time.Calendar, DaggerfallWeatherKind.Sunny), facts.HostElapsedSeconds);   // Travel
                DeliverFacts();                                                                   // Session
                PublishPresentation();                                                            // UiProjection
            }
            else
            {
                ObservePlayerInput(input, firstStep);                                             // Session: the input's list, below
                if (facts.AdmittedStepCount == 0)
                {
                    _camera.Update(State.PlayerControl);                                          // Character
                    _dispatch.ApplyIdleInterfaceActions();                                        // UiProjection
                    DeliverFacts();                                                               // Session
                    PublishPresentation();                                                        // UiProjection
                }
                else
                {
                    // The message line ages with the world it reports on, so it is advanced here rather than
                    // while a mode holds the world still.
                    Presentation.Advance(deltaSeconds * facts.AdmittedStepCount);                 // UiProjection
                    // The worn set is recomputed before the round advances, so a payload that ticks with the clock
                    // reads the body the player is wearing now rather than the one the previous update saw.
                    State.ItemInstances.ReconcileResidentOwners();                                // Items
                    State.HeldEnchantments.Refresh();                                             // Magic
                    _itemCastTriggers.Refresh();                                                  // Magic
                    ItemSouls.ReleasePendingBoundSouls();                                         // Magic
                    // A standing panel request ages on the same admitted world time as everything else.
                    _interactions.AgePanelRequest(deltaSeconds * facts.AdmittedStepCount);       // Interiors
                    // The tutorial's next page waits on play, not on a menu or a held moment.
                    _tutorial.Age(deltaSeconds * facts.AdmittedStepCount);                        // Text

                    // Ordering within this one admitted update is clock, calendar consumers (magic rounds among
                    // them), simulation, then locomotion minutes. A normal game minute is one magic round; a
                    // larger admitted interval uses the same lifecycle catch-up path as rest, travel, and prison,
                    // so no second effect timer can drift from the saved calendar.
                    DaggerfallCalendar calendarBefore = _time.Calendar;
                    double remainderBefore = _time.RemainderSeconds;
                    long MinuteAtStep(uint step) => DaggerfallWorldTime.MinuteAtAdmittedOffset(calendarBefore, remainderBefore,
                        deltaSeconds * step * _time.GameSecondsPerRealSecond);
                    _time.Advance(deltaSeconds * facts.AdmittedStepCount);                        // Time
                    (long minuteBefore, long minuteAfter) =
                        AdvanceCalendar(calendarBefore, DaggerfallCalendarAdvanceKind.OrdinaryPlay);   // Session: the calendar's list, below
                    WorldEncounters.Advance(minuteBefore, minuteAfter);                            // Actors
                    Law.CheckStanding(minuteBefore, minuteAfter);                                 // Society
                    // One admitted update owns one input slice. Later catch-up steps derive only committed
                    // held keyboard/mapped-direction intent; direct axes, direct digital movement, pointer
                    // deltas, and semantic actions do not replay. Simulation and reactions run per step; the
                    // publication below happens once, not once per step.
                    for (uint step = 0; step < facts.AdmittedStepCount; step++)
                    {
                        SimulateStep(step == 0 ? firstStep : new ProductUpdateState(deltaSeconds), facts.Generation,
                            checked(facts.SimulationStep + step), MinuteAtStep(step), MinuteAtStep(checked(step + 1)));   // Session: the step's list
                        DeliverFacts();                                                           // Session
                    }
                    // Locomotion charges the update's minutes once its steps have recorded how they were spent.
                    // A training interval admitted inside a step has already settled its own minutes.
                    _locomotion.AdvanceCalendarMinutes(minuteBefore, minuteAfter, State.Actors.Player.Stats,
                        swimmingFatigueApplies: SwimmingFatigueApplies);                          // Character, Condition
                    // A step that opened a world-holding interaction skips ordinary sprite/impact playback below,
                    // so publish presentation here so the HUD and Worlds shells reflect the opened screen immediately.
                    if (_interactions.HoldsWorldOpen)
                        PublishPresentation();                                                    // UiProjection
                }
            }
        }

        // Sprite playback consumes the Engine-bound outer update identity. It must not run for each private
        // catch-up simulation step above, and it must not run while the world is holding still.
        if (_mode == ProductMode.Playing && !_interactions.HoldsWorldOpen && !_arrivalUnseen
            && facts.LifecycleState == ProductLifecycleState.Running
            && facts.AdmittedStepCount > 0)
        {
            foreach (var appearance in _sites.Appearances) appearance.Advance(facts);            // Scene
            StepHanging(facts);                                                                   // Scene: the hanging pieces' list, below
            StepLooseItems(facts);                                                                // Items: the loose items' list, below
            _appearance.AdvanceMobileFeedback(facts, State.Actors, State.PlayerControl.Position, _soundCover.Blocks);   // Scene
            // A held value is recomputed before anything this update can read it: impacts resolve, the
            // flight advances and presentation publishes against what the player is wearing now.
            _heldEnchantments.Refresh();                                                          // Magic
            ApplyAttackImpacts();                                                                 // Combat
            // Acts a step held behind an enemy hit on the player run once that hit's frame had its chance.
            ApplyDeferredPlayerActs();                                                            // Session: the deferred acts' list, below
            UpdateRangedFlight(facts);                                                            // Combat, Magic: the ranged flight's list, below
            // Every fatigue sink this update reached has now settled, so an emptied pool collapses once here.
            ResolveExhaustion();                                                                  // Condition
            PublishPresentation();                                                                // UiProjection
            // The score follows the world this admitted update settled: a site change or a change of day
            // is real once the step applied it, and the director is told once per admitted update.
            if (Music.Scored) Music.Advance(MusicContext(), _time.Calendar.DayNumber, _activeProfileKey.Site); // Scene
        }
        // The entry screen plays the title's song until a game starts; the world's context then replaces it as any
        // context change does, and a new game's session replaces this one with the loop it retires.
        else if (_mode == ProductMode.Title && !_newGameInitialized && Music.Scored)
            Music.Advance(DaggerfallMusicContext.Title, _time.Calendar.DayNumber, _activeProfileKey.Site);   // Scene
        UpdatePlayerTime(facts);                                                                  // Session: player time's hand-off, below
        // Play time is counted by Worlds Clock.Played; autosave tracks playing steps here.
        if (_mode == ProductMode.Playing && !_arrivalUnseen && facts.LifecycleState == ProductLifecycleState.Running
            && double.IsFinite(facts.FixedDeltaSeconds) && facts.FixedDeltaSeconds > 0)
        {
            _autosave.Passed(facts.FixedDeltaSeconds * facts.AdmittedStepCount);                  // Session
        }
        bool ambientPlaying = _mode == ProductMode.Playing && !_interactions.HoldsWorldOpen && !_arrivalUnseen && Cinematics?.ActiveSource is null
            && DispelChoice.Pending is null && !IdentifyChoice.Open && CreateItemChoice.Pending is null
            && facts.LifecycleState == ProductLifecycleState.Running
            && !PlayerTimeHeld
            && double.IsFinite(facts.FixedDeltaSeconds) && facts.FixedDeltaSeconds > 0;
        double ambientSeconds = ambientPlaying ? facts.FixedDeltaSeconds * facts.AdmittedStepCount : 0;
        SyncWeatherContext(ambientSeconds, ambientPlaying);                                      // Exterior
        FlickerLamps(ambientSeconds);                                                             // Scene
        // A paused or held update reached no impact boundary, so acts it deferred are not performed.
        _actTiming.Drop();                                                                        // Character
        foreach (var appearance in _sites.Appearances) appearance.CompleteAdmittedUpdate();      // Scene
        _arrivalUnseen = false;                                                                   // Session: this update showed the arrival
        LookForAutosave(facts.HostElapsedSeconds);                                                // Session: last, so a save holds the whole update
        return ProductUpdateResult.None;
    }

    /// <summary>
    /// The calendar's list: one calendar interval, already applied to the clock, delivered to its consumers in
    /// their one order. Ordinary play reaches it from <see cref="AdmittedUpdate"/>; rest, travel, prison and quest
    /// time reach it through <see cref="AdvanceElapsedTime"/> and <see cref="AdvanceQuestTime"/>. A quest step
    /// inside the fan-out (or inside ordinary play's simulation steps) can admit an interval of its own, such as training or a cure; that nested interval runs this fan-out
    /// itself and so reaches every consumer once. Consumers that count minutes or rounds therefore
    /// take this interval's own end point, captured before any nested interval, while consumers
    /// that compare against an absolute date read the live calendar and are idempotent.
    /// </summary>
    /// <param name="before">The calendar before the interval was applied.</param>
    /// <param name="kind">What admitted the interval; see <see cref="DaggerfallCalendarAdvanceKind"/>.</param>
    /// <returns>
    /// The interval's minutes, captured before any nested interval. Ordinary play goes on from here in its
    /// update's list (<see cref="AdmittedUpdate"/>): world encounters, standing law, the steps, then
    /// locomotion's minutes. Every other interval has settled locomotion's minutes here.
    /// </returns>
    private (long Before, long After) AdvanceCalendar(DaggerfallCalendar before, DaggerfallCalendarAdvanceKind kind,
        bool resting = false, bool idleFatigue = true)
    {
        bool ordinaryPlay = kind == DaggerfallCalendarAdvanceKind.OrdinaryPlay;
        _locomotion.SetAthletics(
            _passives.PlayerSpecials.Athleticism,
            State.HeldEnchantments.Talents.Athleticism);                                          // Character
        RefreshPassiveMagery();                                                                   // Character
        DaggerfallCalendar after = _time.Calendar;
        long minuteBefore = before.MinuteNumber, minuteAfter = after.MinuteNumber;
        State.RegionalPrices.AdvanceToDay(_time.Calendar.DayNumber);                              // Economy
        WorldConditions.PruneExpired(checked((int)_time.Calendar.DayNumber), checked((int)before.DayNumber));                     // Content/Society (checkpoints WordSpread via BeforeMutation when tokens expire)
        OfficeLedger.AdvanceVacancies(minuteAfter, checked((int)_time.Calendar.DayNumber));       // Society: office vacancy window progression
        SocialConsequences.AdvanceDay(checked((int)_time.Calendar.DayNumber));                    // Society: daily household grudge decay & mourning expiry
        ShopContinuity.AdvanceDay(checked((int)_time.Calendar.DayNumber));                        // Society: shop bereavement reopening, kin/town replacement & jail release
        foreach (DaggerfallPartyDailyOutcome wageOutcome in PartyHire.AdvanceDay(checked((int)_time.Calendar.DayNumber)))
        {
            if (!wageOutcome.Paid || wageOutcome.Deserted)
                Presentation.SetOutcome(wageOutcome.Message);                                     // Dialogue: daily retainer wages, morale & desertion
        }
        AdvanceCouriersAndBoard(before, after);                                                   // Society, Travel: couriers and off-map bands, the board each Sunday
        WordSpread.PruneExpired(minuteAfter);                                                     // Society: elapsed-time word spread
        LocalWeather.State.Advance(_time.Calendar, (minuteAfter - minuteBefore) / 60d);                // Exterior
        if (!ordinaryPlay || minuteAfter - minuteBefore >= 10)
            ResetScheduleWeatherBaseline();                                                       // Society: settle schedules immediately across time jumps/rest
        _sites.Projection.Lighting.UpdateAmbient(_time.Calendar.Sky, _tuning.Weather.Daylight(_time.Calendar, LocalWeather.Current));   // Scene
        _exterior.UpdateResidentCityLights();                                                     // Exterior
        // The gates follow the clock as the lights do, whatever moved it, so an hour that passes while the world is
        // held (resting, world.hour, a held playtest) swaps them at once rather than at the next playing step.
        _exterior.SyncCityGates();                                                                // Exterior
        State.Quests.AdvanceClocks(State.Variables, before, _time.Calendar);                      // Quests
        // Daily conditions and ordinary source-order operations observe the same admitted calendar
        // after rest, travel, prison, or another interval, including an interval with no clock expiry.
        if (kind is DaggerfallCalendarAdvanceKind.Elapsed or DaggerfallCalendarAdvanceKind.ElapsedDeferringSkills)
        {
            State.Quests.Advance(State.Variables, _time.Calendar);                                // Quests
            State.Quests.ReconcileFoeCommands();                                                  // Quests
        }
        _dialogue?.SynchronizeWorldState();                                                       // Dialogue
        _dialogue?.RefreshEligibility();                                                          // Dialogue
        if (kind is DaggerfallCalendarAdvanceKind.Elapsed or DaggerfallCalendarAdvanceKind.QuestAction)
        {
            State.SkillUses.RaiseSkills(_time.Calendar.ToAbsoluteSeconds());                      // Character
            State.LevelUps.BeginIfEligible();                                                     // Character
        }
        State.Social.AdvanceElapsedMinutes(minuteBefore, minuteAfter);                            // Society
        foreach (string line in Banking.AdvanceLoans(before, after)) Presentation.SetOutcome(line); // Economy, its lines UiProjection
        _vampirism.AdvanceQuestOpportunities(before, after);                                      // Afflictions
        _lycanthropy.AdvanceQuestOpportunities(before, after);                                    // Afflictions
        foreach (string line in QuestWork.StartDueInvitations()) Presentation.SetOutcome(line);   // Quests, its lines UiProjection
        ExpireConjuredItems();                                                                    // Session: the conjured items' list, below
        AdvanceRounds(before, after, ordinaryPlay, resting);                                      // Session: the round's list, below
        // An elapsed interval announces the holiday it ends on once, when it completes, rather than
        // every holiday its slices cross (CompleteTimeIncrease).
        if (ordinaryPlay) AnnounceHoliday();                                                      // Time
        if (!ordinaryPlay)
        {
            // Rest suppresses newly incurred idle loss, and training charges its own source fatigue
            // cost instead, while travel, prison, and other elapsed callers still settle every
            // calendar minute through this existing owner. Any accepted movement seconds carried
            // from the prior admitted update are settled before reset.
            _locomotion.AdvanceCalendarMinutes(minuteBefore, minuteAfter, State.Actors.Player.Stats,
                includeIdleFatigue: !resting && idleFatigue, swimmingFatigueApplies: SwimmingFatigueApplies);   // Character, Condition
        }
        return (minuteBefore, minuteAfter);
    }

    /// <summary>
    /// The elapsed interval's list: a rest, travel, prison or other ruleset-owned interval, passed through the one
    /// calendar. A caller resumes <see cref="DaggerfallCalendarAdvance.RemainingSeconds"/> after handling a
    /// consequence; only the portion the calendar accepted reaches the calendar's consumers. An owner that passes
    /// time is handed this as an input, bound to its own kind of interval (a <c>Func&lt;long, ...&gt;</c> the session
    /// builds where it composes that owner), and never calls the session for it.
    /// </summary>
    internal DaggerfallCalendarAdvance AdvanceElapsedTime(long gameSeconds,
        IReadOnlyList<(int Identity, long SecondsFromNow)>? consequences = null,
        bool deferSkillAdvancement = false, bool resting = false, bool idleFatigue = true,
        bool completeTimeIncrease = true)
    {
        DaggerfallCalendar calendarBefore = _time.Calendar;
        DaggerfallCalendarAdvance advance = _time.AdvanceInterval(gameSeconds, consequences ?? [], resting ? "resting" : "passing time");   // Time
        AdvanceCalendar(calendarBefore,
            deferSkillAdvancement ? DaggerfallCalendarAdvanceKind.ElapsedDeferringSkills : DaggerfallCalendarAdvanceKind.Elapsed,
            resting: resting, idleFatigue: idleFatigue);                                          // Session: the calendar's list
        // Elapsed travel/service/debug time can cross dawn, dusk, or shelter boundaries without an Engine admitted
        // frame; rest runs many short slices and reconciles once at rest completion in ApplyRest.
        if (advance.AppliedSeconds > 0 && !resting)
            ReconcileNpcProjection(immediate: true);                                              // Actors
        // No admitted update refills Stamina through elapsed time, so the time itself does.
        if (advance.AppliedSeconds > 0)
        {
            _condition.Stamina.Fill(State.Actors.Player.Stats);                                   // Condition
            _guard.Rest(advance.AppliedSeconds);                                                  // Combat
        }
        // Rest and travel admit many slices and complete the time increase once, at their end.
        if (!resting && completeTimeIncrease && advance.AppliedSeconds > 0) CompleteTimeIncrease();   // Session: the increase's end, below
        return advance;
    }

    /// <summary>A quest-owned elapsed interval through the one calendar, without re-running quest tasks.</summary>
    private void AdvanceQuestTime(long gameSeconds, bool idleFatigue = true)
    {
        DaggerfallCalendar calendarBefore = _time.Calendar;
        var advance = _time.AdvanceInterval(gameSeconds, [], "quest");                                     // Time
        AdvanceCalendar(calendarBefore, DaggerfallCalendarAdvanceKind.QuestAction, idleFatigue: idleFatigue);   // Session: the calendar's list
        if (advance.AppliedSeconds > 0) CompleteTimeIncrease();                                   // Session: the increase's end, below
    }

    /// <summary>
    /// The end of one synthetic time increase (a rest, a journey, a service): held items reroll once and the day it
    /// ended on announces its holiday, as the donor shows only the current holiday's text.
    /// </summary>
    private void CompleteTimeIncrease()
    {
        _itemCastTriggers.CompleteTimeIncrease();                                                 // Magic
        AnnounceHoliday();                                                                        // Time
    }

    /// <summary>The holiday the calendar names where the player stands, announced once.</summary>
    private void AnnounceHoliday()
    {
        if (_holidays.Observe(_time.Calendar, _site.Region, _site.ActiveSite?.Kind,
                _definitions.TextPresentation) is { } line)                                       // Time
            Presentation.SetOutcome(line);                                                        // UiProjection
    }

    /// <summary>The career's magery penalty on maximum magicka, in the light where the player is.</summary>
    private void RefreshPassiveMagery() =>
        _passives.RefreshMagery(State.Actors.Player.Stats, State.Actors.Player.Actor.Entity, dark: !InSunlight());   // Character

    /// <summary>
    /// The round's list: advances Worlds' <c>Bodies</c> clock across the full interval with no two-day cap,
    /// interleaves healing and harm minute-by-minute, evaluates sunlight and full moon while they shine, and
    /// advances worn-item triggers across the whole stretch.
    /// </summary>
    private void AdvanceRounds(DaggerfallCalendar before, DaggerfallCalendar after, bool ordinaryPlay, bool resting)
    {
        double targetClockMinutes = _time.AbsoluteGameSeconds / DaggerfallCalendar.SecondsPerMinute;
        long minuteBefore = before.MinuteNumber;
        long minutes = after.MinuteNumber - minuteBefore;
        if (minutes <= 0)
        {
            // Sub-minute intervals still expire Worlds timed effects whose deadline falls inside the minute (e.g. temple blessings).
            State.Effects.AdvanceTo(targetClockMinutes, trackCalendarDays: true);                 // Magic
            return;
        }

        long roundBefore = State.Effects.MagicRounds;
        _lycanthropy.AdvanceRound(before, after);                                                 // Afflictions
        _lycanthropy.Refresh();                                                                   // Afflictions

        bool synthetic = !ordinaryPlay && !resting;
        bool exposedToSky = Expedition.Open
            ? Expedition.UnderSky
            : DaggerfallHeldEnchantments.InSunlight(isDay: true, _activeProfileKey.Kind, State.Crime.InPrison);
        bool inDungeon = !Expedition.Open && _activeProfileKey.Kind == DaggerfallWorldProfileKind.Dungeon;
        bool vampire = State.RacialOverrides.Current?.IsVampire == true;
        bool holy = (vampire || _passives.PlayerSpecials.HolyDamage) && InHolyPlace();
        bool hasPassives = _passives.HasActiveWork(vampire, holy, exposedToSky, State.Swimming.IsSwimming);
        bool hasHeldPeriodic = State.HeldEnchantments.HasPeriodicWork;

        static bool IsDayAtMinute(long minute) =>
            DaggerfallCalendar.FromAbsoluteSeconds(minute * DaggerfallCalendar.SecondsPerMinute).IsDay;
        bool SunlightAt(long minute) => exposedToSky && IsDayAtMinute(minute);
        bool DarkAt(long minute) => inDungeon || !IsDayAtMinute(minute);

        if (!hasPassives && !hasHeldPeriodic)
        {
            State.Effects.AdvanceTo(targetClockMinutes, trackCalendarDays: true);                 // Magic
            State.Effects.AdvanceMagicRoundCounter(minutes);                                      // Magic
            State.HeldEnchantments.AdvanceRounds(minutes, synthetic: synthetic, sunlightAt: SunlightAt);   // Magic
        }
        else
        {
            var player = State.Actors.Player;
            for (long offset = 0; offset < minutes; offset++)
            {
                long minute = minuteBefore + offset + 1;
                long round = roundBefore + offset;
                State.Effects.AdvanceTo(minute, trackCalendarDays: true);                         // Magic
                State.Effects.AdvanceMagicRoundCounter(1);                                        // Magic
                if (hasPassives && !player.IsDefeated && round % 4 == 0)
                {
                    bool sunlight = SunlightAt(minute);
                    bool dark = DarkAt(minute);
                    DaggerfallPassiveRounds beat = _passives.Beat(vampire, holy, dark, sunlight, State.Swimming.IsSwimming);   // Character
                    if (beat.Regenerates) _vitality.RestoreSpellTrack(player.Actor, TrackId.Parse("health"), 1);               // Condition
                    if (beat.Damage > 0) AppendEffectDamage(new(_vitality.ResolvePassiveDamage(player.Actor, beat.Damage)));   // Condition
                }
                if (hasHeldPeriodic)
                    State.HeldEnchantments.AdvanceOneRound(minute, SunlightAt(minute), synthetic);   // Magic
                else
                    State.HeldEnchantments.AdvanceRounds(1, synthetic: synthetic);                   // Magic

                if (player.IsDefeated)
                {
                    long remaining = minutes - (offset + 1);
                    if (remaining > 0)
                    {
                        State.Effects.AdvanceTo(targetClockMinutes, trackCalendarDays: true);     // Magic
                        State.Effects.AdvanceMagicRoundCounter(remaining);                        // Magic
                        State.HeldEnchantments.AdvanceRounds(remaining, synthetic: synthetic);    // Magic
                    }
                    break;
                }
            }
            State.Effects.AdvanceTo(targetClockMinutes, trackCalendarDays: true);                 // Magic
        }

        _itemCastTriggers.AdvanceRounds(minutes, synthetic: synthetic, resting: resting, roundBefore: roundBefore);   // Magic
    }

    /// <summary>The stationed people in the scene, present in the world.</summary>
    private IEnumerable<ActorState> StationedActors()
    {
        foreach (DaggerfallNpc npc in State.Npcs.All)
            if (Stationed(npc, out ActorState actor)) yield return actor;
    }

    /// <summary>
    /// Whether a person stands at a place of their own, so that their facing is the notice's: a site's fixed person, a cast
    /// individual or a quest's. Not a walking townsperson; not one who fights, a companion at the player's side among them; not a
    /// spectre that drifts; and not one asleep or up and facing an intruder, whom the night routine turns.
    /// </summary>
    private bool Stationed(DaggerfallNpc npc, out ActorState actor) =>
        State.Actors.TryGet(npc.DurableId, out actor!)
        && npc.Kind is DaggerfallNpcKind.Static or DaggerfallNpcKind.Questor && npc.Presence == DaggerfallNpcPresence.Active
        && !Fights(actor)
        && !_enemyBehavior.Drifts(npc.DurableId)
        && !(actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? overlay) && (overlay.IsSleeping || overlay.AwakenedByIntruder));

    /// <summary>Everyone who walks takes the step they asked for, once in each step in which anybody could ask.</summary>
    private void WalkTogether(ulong simulationStep, float seconds)
    {
        if (State.PlayerControl.Position is not null) Steps.WalkOn(simulationStep, seconds, MakesWay);
    }

    /// <summary>
    /// Whether somebody on foot who goes nowhere steps aside for whoever can't get by: a guard in a gate, a stroller who has
    /// paused, a companion waiting for the player, an enemy with nobody to go after. One who can't move, talks with the player,
    /// sleeps, is still in a blow they strike, or stands at a place of their own holds their ground.
    /// </summary>
    private bool MakesWay(ActorState actor) =>
        _enemyBehavior.NavigationMode(actor.DurableId) == ActorNavigationMode.Ground
        && !_enemyBehavior.Held(actor.DurableId)
        && !PursuitCoordinator<IProductFact>.InBlow(actor, _latestUpdateGeneration ?? 1UL, _latestSimulationStep ?? 1UL)
        && _dialogue?.CurrentNpc()?.DurableId != actor.DurableId
        && !(actor.Actor.TryGet<ActorOverlayComponent>(out ActorOverlayComponent? overlay) && (overlay.IsSleeping || overlay.AwakenedByIntruder))
        && !(State.Npcs.TryGet(actor.DurableId, out DaggerfallNpc? npc) && Stationed(npc, out _));

    /// <summary>
    /// Whether an actor who may fight has something to fight with, somebody to go after, or the player's side to keep. The
    /// necromancers and summoners a few dungeons place as people may fight and have no attack: they stand and talk.
    /// </summary>
    private bool Fights(ActorState actor) =>
        actor.Actor.TryGet<ActorHarmPolicy>(out ActorHarmPolicy? harm) && harm.IsCombatant
        && (DefinitionsByActor.TryGetValue(actor.DurableId, out DaggerfallActorDefinition? definition) && definition.ActionId is not null
            || actor.Pursuit.State != PursuitState.Idle
            || actor.Actor.TryGet<FactionComponent>(out FactionComponent? faction) && faction.EffectiveTeam == "player-ally");

    /// <summary>Turns a stationed person to the player who has just spoken to them.</summary>
    internal void FaceSpeaker(long id)
    {
        if (State.PlayerControl.Position is { } player && State.Npcs.TryGet(id, out DaggerfallNpc? npc) && Stationed(npc, out ActorState actor))
            _notice.SpokenTo(actor, player.ToVector());
    }

    /// <summary>
    /// One simulation step: input, world time, and reactions. Publication is the caller's:
    /// the admitted update publishes once after all its steps, and direct callers publish
    /// with the step.
    /// </summary>
    private void SimulateStep(ProductUpdateState update, ulong generation, ulong simulationStep,
        long? swimmingMinuteBefore = null, long? swimmingMinuteAfter = null)
    {
        if (Law.ModalOpen) return;
        _playerTime.ClearWorldAction();                                                           // Time
        _latestUpdateGeneration = generation;                                                     // Session
        _latestSimulationStep = simulationStep;                                                   // Session
        _activities.Step(generation, simulationStep, update.DeltaSeconds);                        // Combat
        if (State.DungeonActions.TryGetValue(_activeProfileKey, out DaggerfallDungeonActionGraph? actionGraph))
            actionGraph.Advance(update.DeltaSeconds);                                             // Interiors
        DaggerfallMolagBalEffects.Reconcile(State.Effects, _artifacts.MolagBalEquipped);          // Magic
        _combat.AdvanceEquipment(update.DeltaSeconds);                                            // Combat
        CarriedLight.Burn(update.DeltaSeconds);                                                   // Items
        State.Kit.AttackExecution.ObserveTimeline(generation, simulationStep);                    // Combat

        // The player's movement, with the doors, gates, triggers and terrain it meets at the point it meets them.
        DaggerfallPlayerStep player = _movement.ApplyControls(update, State.Encumbrance.Read().CanMove);   // Character, Items' load
        State.Transport.Reconcile(State.Inventory.Read(), _activeProfileKey.Kind);                // Travel
        _movement.BeginLocomotion(ref player, update);                                            // Character
        _doors.Advance(update.DeltaSeconds);                                                      // Interiors
        _sites.Projection.AdvanceMotion(update.DeltaSeconds);                                     // Exterior
        player.Environment = _exterior.CharacterEnvironment(State.PlayerControl.Motion);         // Exterior
        ReconcileTriggers(player.Environment, simulationStep, actionGraph);                       // Session: the triggers' list, below
        _movement.ShapeLocomotion(ref player, update, generation, simulationStep, _exterior);    // Character: water (Exterior's surface), climbing, levitation
        if (State.Transport.RideTuning is not null)
            player.Locomotion = State.Transport.RideStep(player.Locomotion, update, player.ActiveWater is not null,
                _locomotion.CanGallop(State.Actors.Player.Stats, _tuning.Transport.GallopFatigueReserve), State.PlayerControl);   // Travel, Character: the gallop's fatigue
        _movement.ConstrainLocomotion(ref player);                                                // Character: control restrictions, slowfall
        _movement.Move(ref player, update);                                                       // Character
        if (player.Movement is { } ridden)
            State.Transport.Ride.Moved(ridden.Displacement, update.DeltaSeconds, ridden.Motion.Grounded);   // Travel
        if (player.Movement is not null && _activeProfileKey.Kind == DaggerfallWorldProfileKind.Exterior)
        {
            _exterior.HoldPlayerInsideWorldEdge();                                                // Exterior
            _exterior.FollowPlayerOnTheRoad();                                                    // Exterior
            // A player who has dropped beneath the terrain is stood back on it rather than falling for ever.
            _ = _exterior.RecoverPlayerBelowTerrain();                                            // Exterior
            // A terrain cell can remain resident while the location on it is unloaded.
            // Its live wilderness actors still use the admitted terrain and actor owners.
        }
        if (player.Movement is not null)
            ReconcileTriggers(player.Environment, simulationStep, actionGraph);                   // Session: the triggers' list, below
        if (player.Movement is not null && State.DungeonDiscoveries.TryGetValue(_activeProfileKey, out DaggerfallDungeonDiscovery? discovery))
            _dungeonVisibility.Observe(discovery, State.PlayerControl, _doors, player.Environment, simulationStep,
                _tuning.Camera.EyeHeight, _exterior.LocalCompensation);                           // Interiors
        _movement.CompleteLocomotion(ref player, update, swimmingMinuteBefore, swimmingMinuteAfter,
            _time.Calendar.MinuteNumber);                                                         // Character: swimming, landing, climbing
        if (player.Movement is { } acceptedMovement && player.PositionBefore is { } previousPosition)
            _appearance.AdvanceFootsteps(previousPosition, acceptedMovement.Transform.Translation,
                player.MotionBefore.Grounded, State.PlayerControl.Motion.Grounded, player.WasSwimming, player.Swimming.Swimming,
                player.ActiveWater is not null && !player.Swimming.Swimming,
                State.Transport.IsOnFoot && !player.Climb.Climbing && !player.Levitation.IsLevitating,
                DaggerfallSiteAppearance.SnowUnderfoot(_time.Calendar.Season, LocalWeather.Climate),
                State.Transport.Mode);                                                            // Scene
        if (player.HardLanding) _appearance.PlayHardLanding();                                    // Scene, Character's landing
        if (player.Swimming.Drowning)
            AppendDamage(_vitality.ResolveDrowning(State.Actors.Player.Actor), DaggerfallDamageCause.Drowning, 0);   // Condition
        if (_vitality.ResolveLanding(State.Actors.Player.Actor, player.Landing, State.Effects.PreventsFallDamage(DaggerfallActorIdentity.PlayerEntityId)) is { } fall)
            AppendDamage(fall, DaggerfallDamageCause.Fall, 0);                                    // Condition
        // Trigger geometry is the row each trigger last reconciled with. Actor navigation asks those rows
        // whether an actor stands in water, so after the origin moves they are reconciled again in the new
        // frame before any actor steps. The player's place relative to the water is unchanged by it.
        if (_exterior.RebaseExteriorIfNeeded())                                                   // Exterior
            ReconcileTriggers(_exterior.CharacterEnvironment(State.PlayerControl.Motion), simulationStep, actionGraph);   // Session: the triggers' list
        if (player.Movement is not null && player.Alive && _sites.ActivateLocationAtPlayer())    // Interiors: the crossing
            ReconcileTriggers(_exterior.CharacterEnvironment(State.PlayerControl.Motion), simulationStep, null);   // Session: the triggers' list
        StrikeFeel.Step(update.DeltaSeconds);                                                     // Combat
        _appearance.JoltHeld(StrikeFeel.Arms);                                                    // Scene
        _camera.Update(State.PlayerControl, _appearance.MountEyeLift(_tuning.Camera.EyeHeight)); // Character

        // An unloaded location has already destroyed its own actors (roster UnloadSite), so the
        // steps below see only live actors: wilderness spawns and resident neighbouring locations.
        // Location-scoped consumers (law, civilians, NPC projection, quest placements) keep their
        // own loaded-location guards.
        if (!player.Alive || State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Current <= 0d) return;
        _ = _encounters.MaterializePending(_activeProfileKey.LogicalId, pending => WorldEncounters.Place(pending, simulationStep));   // Actors
        if (State.PlayerControl.Position is WorldPoint playerPosition)
        {
            _ = OverlandParties.StepPendingClashSpawns(playerPosition);                                                               // Travel, Actors
            if (_activeProfileKey.Kind == DaggerfallWorldProfileKind.Dungeon)
                _ = OverlandParties.StepPendingDungeonRetainerStaging(_sites.Projection.Inputs, playerPosition, TryResolveRetainerCatchUpPose); // Travel, Actors
        }
        _nearbySpawn.BringExpected();                                                             // Actors: a start's opening foes
        if (Law.Update(update.DeltaSeconds) is { } arrest) Arrest(arrest);                       // Society
        if (Law.ModalOpen) return;
        StepFeudVendetta(update.DeltaSeconds);                                                    // Society: active blood-feud kin & hunter retaliation
        _reactions.Step(State.Actors, update.DeltaSeconds, ThrownLanding);                       // Actors
        _hazards.Step(update.DeltaSeconds);                                                       // Combat
        WildNavigation.Update(State.PlayerControl.Position,
            _sites.Projection.Inputs.ProfileKind == DaggerfallWorldProfileKind.Exterior, update.DeltaSeconds,
            _sites.Projection.Inputs.Geometry.NavigationGridId);                                   // Exterior: the wild grid walkers path on
        IndoorNavigation.Update(State.PlayerControl.Position,
            _sites.Projection.Inputs.ProfileKind != DaggerfallWorldProfileKind.Exterior, update.DeltaSeconds);   // Interiors: the indoor grid, shut doors refused
        _enemyBehavior.Update(State.PlayerControl, generation, simulationStep, update.DeltaSeconds, _facts);   // Actors
        _notice.Step(State.PlayerControl.Position?.ToVector(), StationedActors(), _dialogue?.CurrentNpc()?.DurableId, update.DeltaSeconds,
            generation, simulationStep);                                                          // Actors: a stationed person's facing, and its look round at the player come near
        // The guard steps before the blows that may meet it, and before the player's own swing below.
        PlayerAttack.StepGuard(update.DeltaSeconds, generation, simulationStep);                  // Combat
        // Enemy attack-start facts must reach presentation before the post-enemy actions below.
        // Strikes whose damage frame comes due on this step, immediate (no damage-frame) ones among
        // them, are resolved here so a lethal result also stops the remainder of this step; while a
        // strike at the player is still in flight, input and progression wait for the update's
        // boundary. DeliverFacts remains a stable-batch boundary; any facts emitted by these
        // reactions wait for the existing caller boundary.
        DeliverFacts();                                                                           // Session
        ApplyAttackImpacts();                                                                     // Combat
        // Enemy reactions resolve inside this admitted step. A lethal reaction owns the rest of
        // the step: do not toggle equipment, attack, activate a target, or advance
        // quests after the player has been defeated. DeliverFacts still runs at the caller boundary,
        // so the mode transition and death presentation are published from the committed outcome.
        // Whoever has asked for a step by now still takes it.
        if (State.Actors.Player.IsDefeated
            || State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Current <= 0d)
        {
            WalkTogether(simulationStep, update.DeltaSeconds);                                    // Actors
            return;
        }
        // An enemy hit on the player already in flight holds the step's own acts for the update's impact boundary.
        if (_actTiming.PerformNow(DaggerfallPlayerActs.Read(update)) is { } acts) ApplyPlayerActs(acts);   // Character, then the acts' list below
        else _appearance.UpdateRightHandEquipment(State.Equipment.Read(), State.WeaponDrawn);    // Scene
        EnterOpenedDoor();                                                                        // Session: the held entry, below
        PlayerAttack.Step(update.DeltaSeconds, generation, simulationStep);                       // Combat
        // A swing begun this step has taken the arms from the guard, so what is drawn is what counts.
        _appearance.ShowGuard(_guard.Height, _guard.Falling);                                     // Scene
        _condition.Stamina.Step(State.Actors.Player.Stats, update.DeltaSeconds);                  // Condition
        // Tasks consume the state committed by this admitted step. Clock actions mutate only the
        // quest clock state; elapsed duration is still consumed by the calendar owner.
        State.Quests.Advance(State.Variables, _time.Calendar, update.DeltaSeconds);               // Quests
        _dialogue?.SynchronizeWorldState();                                                       // Dialogue
        if (_exterior.ActiveLocationLoaded) State.Quests.AdmitPlacements(_sites.Projection.Inputs, QuestPlacement);   // Quests
        State.Quests.ReconcileFoeCommands();                                                      // Quests
        ReconcileNpcProjection();                                                                 // Actors
        Population.Step(simulationStep, update.DeltaSeconds);                                     // Actors
        ReconcileGuardLiveryIfAllegianceChanged();                                                // Society, Scene: live liege-livery guard sync
        HomeNightRoutine.Step(_sites.Projection.Inputs, _sites.Projection.Lighting, _appearance, _time.Calendar.Sky, update.DeltaSeconds);   // Society
        WalkTogether(simulationStep, update.DeltaSeconds);                                        // Actors: everyone who walks has asked by now
        _dialogue?.RefreshEligibility();                                                          // Dialogue
    }

    /// <summary>
    /// One step outside an admitted update, for callers that drive the session step by step. It has no
    /// animation boundary of its own, so its end is that boundary.
    /// </summary>
    internal void Update(ProductUpdateState update, params ReadOnlySpan<ProductInputEvent> input)
    {
        _enemyBehavior.BeginAdmittedUpdate();                                                     // Actors
        InputRefusals.Age(update.DeltaSeconds);                                                   // Character
        _input.Consume(input, update.DeltaSeconds);                                               // Character
        ObservePlayerInput(input, update);                                                        // Session: the input's list, below
        SimulateStep(update, 0, 0);                                                               // Session: the step's list
        DeliverFacts();                                                                           // Session
        ApplyDeferredPlayerActs();                                                                // Session: the deferred acts' list, below
        ResolveExhaustion();                                                                      // Condition
        PublishPresentation();                                                                    // UiProjection
        if (Music.Scored) Music.Advance(MusicContext(), _time.Calendar.DayNumber, _activeProfileKey.Site);  // Scene
    }

    /// <summary>
    /// The first publication's list, for a client that attaches: it starts with its game menu closed, since a menu left
    /// open by a page that went away must not hold the world for a client that cannot see it, and a fresh page holds
    /// none of the art or the travel map's places, so both are asked for again before the weather and the publication.
    /// </summary>
    public void PublishInitial()
    {
        _interactions.SetMenuOpen(false);                                                         // Session: the open interactions
        _hud.RequestArt();                                                                        // UiProjection
        _hud.RequestTravelPlaces();                                                               // UiProjection
        SyncWeatherContext();                                                                     // Exterior
        PublishPresentation();                                                                    // UiProjection
    }

    /// <summary>
    /// The publication's list: what the HUD and the world show of this moment, once per publication. The values that
    /// follow the worn set and the light refresh first, the HUD frame reads every panel, then the world's presentation
    /// follows the player's hand, light and the actors.
    /// </summary>
    private void PublishPresentation()
    {
        _heldEnchantments.Refresh();                                                              // Magic
        RefreshPassiveMagery();                                                                   // Character
        _lycanthropy.Refresh();                                                                   // Afflictions
        _appearance.RefreshEnemyVoices(State.Actors);                                             // Scene
        DaggerfallConcealmentEffects.Publish(State.Effects, DaggerfallActorIdentity.PlayerEntityId, Slots);   // Magic
        DaggerfallDoorMagicEffects.Publish(State.Effects, DaggerfallActorIdentity.PlayerEntityId, Slots);     // Magic
        _appearance.RetireUnavailableMagic(State.Actors, State.ItemInstances.ContainsUnique);    // Scene
        WorldsUi.SyncDialogueLifecycle();                                                         // UiProjection: Worlds Talk sync
        WorldsUi.SyncPackLifecycle();                                                             // UiProjection: Worlds Pack/Loot sync
        Activation.Aim(_mode == ProductMode.Playing && !_interactions.HoldsWorldOpen
            ? _input.ResolveCurrentLook(State.PlayerControl) : null);                              // Interiors: the prompt's target, its building discovered
        HudFrames.Publish(new DaggerfallHudSession(_mode, _newGameInitialized, LatestPanelRequest, _saveSlots, _saveSlotDiagnostic, _bundleChoice.Offered,
            _quit.View(_mode, _time.Played, () => _autosave.SavesOnQuitting), _autosave.Shows));   // UiProjection
        _appearance.UpdateRightHandEquipment(State.Equipment.Read(), State.WeaponDrawn);         // Scene
        Vector3 facing = ActorHeading.Forward(State.PlayerControl.YawRadians);
        Vector3? candlePosition = !State.Actors.Player.IsDefeated && State.PlayerControl.Position is { } playerPosition
            && State.Effects.Active.Any(effect => effect.Definition.Key == DaggerfallIllusionEffects.LightKey)
            ? playerPosition.ToVector() + new Vector3(facing.X * _tuning.NormalLight.Distance,
                _spatial.CurrentController.Shape.StandingHeight * _tuning.NormalLight.HeightFraction,
                facing.Z * _tuning.NormalLight.Distance) : null;                                 // Magic: the Light spell's candle
        _sites.Projection.Lighting.UpdateMobileLights(State.Actors.All, _roster.Definitions, _definitions.Mobiles);   // Scene
        IReadOnlyList<DaggerfallDungeonSpellFlightView> spellFlights = SpellFlights.Views();     // Magic
        _sites.Projection.Lighting.UpdateSpellLights(spellFlights);                              // Scene
        _sites.Projection.Lighting.UpdateMagicCandle(candlePosition, _tuning.NormalLight);       // Scene
        _appearance.UpdateMagicCandle(candlePosition);                                            // Scene
        _sites.Projection.Lighting.UpdateCarriedLight(!State.Actors.Player.IsDefeated && State.PlayerControl.Position is { } bearer
            ? CarriedLight.Flame(bearer.ToVector(), State.PlayerControl.YawRadians,
                _sites.Projection.Inputs.ProfileKind == DaggerfallWorldProfileKind.Exterior) : null);   // Scene, Items' torch, lantern or candle
        if (State.PlayerControl.Position is { } shadowFeet)
        {
            _sites.Projection.Lighting.UpdateShadowSector(shadowFeet.ToVector(), Options.LampShadows);   // Scene: the lamps near the player cast
            _exterior.UpdateResidentShadowSectors(shadowFeet.ToVector(), Options.LampShadows);           // Exterior: and a neighbouring town's
        }
        if (State.PlayerControl.Position is { } eyeFeet)
            _viewLight.Update(() => _exterior.ViewLight(eyeFeet.ToVector() + Vector3.UnitY * _tuning.Camera.EyeHeight));   // Scene, Exterior
        foreach (var appearance in _sites.Appearances) appearance.UpdateDirections(State.Actors, _camera.Viewpoint);   // Scene
        ShowOverland();                                                                           // Travel: the travel map, below
        _appearance.Publish(State.Actors, _groundContainers.All.Where(pair => pair.Value.PropertyPlacement is null).ToDictionary(),
            _latestUpdateGeneration is ulong generation && _latestSimulationStep is ulong simulationStep
                ? _combat.ReadRangedFlights(generation, simulationStep) : [],
            State.Effects.PerceptionFor, spellFlights, State.Npcs.IsGameplayActive,
            id => _groundContainers.Read(id) is { } contents ? _inventoryUi.GroundLook(id, contents) : null, _overland.Facts);   // Scene
        _overlays.Publish();                                                                      // Developer
    }

    /// <summary>
    /// The travel map's list for a publication: while the expedition is open its world stands under the map's camera at
    /// the player's eye, and once it closes the player's camera is active again. The weather's list, after it, leaves
    /// the backdrop to the map's land while it shows.
    /// </summary>
    private void ShowOverland()
    {
        if (Expedition.Open && State.PlayerControl.Position is { } feet)
            _overland.Show(Expedition, feet.ToVector() + (Vector3.UnitY * _tuning.Camera.EyeHeight),
                _time.Calendar.Season == DaggerfallSeason.Winter, 1 - _tuning.Weather.Daylight(_time.Calendar, DaggerfallWeatherKind.Sunny),
                LocalWeather.State.ForClimate(Expedition.Policy.Climate(Expedition.Party)));   // Travel
        else _overland.Close();                                                                  // Travel
    }

    /// <summary>The mobile the travel map draws the party as: the class figure of the player's career, the donor's first class's for a custom one.</summary>
    private int PartyMobile()
    {
        IReadOnlyList<DaggerfallCareerDefinition> careers = _definitions.Catalogs.Careers;
        string career = State.Character.Identity.CareerId;
        int index = Enumerable.Range(0, careers.Count).FirstOrDefault(at => careers[at].Id == career);
        return DaggerfallEncounterActors.FirstClassMobile + index;
    }

    /// <summary>
    /// What a change of mode does to the Dead screen. Entering death closes the conversation, so the next snapshot carries
    /// the canonical null dialogue beside the death projection, and the first entry plays the player's death; the fade to
    /// black and the camera's fall follow in <see cref="AdvanceDeath"/>. Play or the title clears the screen.
    /// </summary>
    private void ApplyDeathMode(ProductMode mode)
    {
        if (mode == ProductMode.Dead)
        {
            _dialogue?.Close();                                                                   // Dialogue
            NoticeBoardPanel.Close();                                                             // UiProjection
            if (_deathScreen.Enter())                                                             // UiProjection
                _appearance.PlayPlayerDeath(_latestUpdateGeneration ?? 1UL, _latestSimulationStep ?? 1UL);   // Scene
        }
        else if (mode is ProductMode.Playing or ProductMode.Title)
            _deathScreen.Clear();                                                                 // UiProjection
    }

    /// <summary>
    /// The death's fade, on a dead update's admitted seconds: the view fades to black while the existing Engine camera falls
    /// from the eyes to the floor (a presentation pose that keeps the authoritative player pose; a replacement session
    /// restores its ordinary camera), and the death screen's choices open once it is black.
    /// </summary>
    private void AdvanceDeath(double seconds)
    {
        if (_deathScreen.Advance(seconds) && State.PlayerControl.Position is not null)          // UiProjection
            _camera.Update(State.PlayerControl, -_tuning.Camera.EyeHeight * _deathScreen.CameraDrop);   // Character
    }

    /// <summary>
    /// The collapse's list: what an emptied Fatigue pool does, in order, once every fatigue sink of the admitted
    /// update has settled. Condition decides whether the player collapses and how the collapse ends; the other
    /// lines are its consequences in their own domains. Out of water with no enemy near, the player drops for one
    /// hour, recovers one rest hour and tallies Medical; in water or near an enemy the collapse is fatal. Either
    /// outcome leaves the pool non-empty or the player dead, so a pool that stays empty never collapses twice.
    /// </summary>
    internal void ResolveExhaustion()
    {
        if (_mode != ProductMode.Playing || State.Actors.Player.IsDefeated
            || !_condition.Exhausted(State.Actors.Player.Stats)) return;                         // Condition
        Collapse(State.Swimming.IsSwimming, _senses.EnemyNearby());                               // Session: the collapse, below
    }

    /// <summary>
    /// The collapse's list, wherever the player drops (in the world or on the expedition map): in water or with enemies
    /// near it is fatal; otherwise an hour passes where they fell and they wake with the collapse's recovery.
    /// </summary>
    private void Collapse(bool inWater, bool enemiesNearby)
    {
        // The donor cancels movement as the player drops.
        _input.Neutralize();                                                                      // Character
        _locomotion.Neutralize();                                                                 // Character
        NeutralizeGuard();                                                                        // Combat
        State.Transport.Ride.Reset();                                                             // Travel
        if (inWater || enemiesNearby)
        {
            var (death, line) =
                _condition.CollapseFatally(State.Actors.Player.Actor, inWater, _definitions.TextPresentation);   // Condition
            AppendDamage(death, DaggerfallDamageCause.Exhaustion, 0);                             // Session
            DeliverFacts();                                                                       // Session
            // The collapse text stands over the death's own damage line.
            Presentation.SetOutcome(line);                                                        // UiProjection
            return;
        }
        _ = AdvanceElapsedTime(DaggerfallRestPolicy.SecondsPerRestHour, idleFatigue: false);      // Time
        // A consequence of the hour itself (a poison round, a quest) may have ended the player.
        DeliverFacts();                                                                           // Session
        if (State.Actors.Player.IsDefeated) return;
        (bool rapidHealing, bool noRegeneration) = _rest.CharacterTraits(_passives.PlayerSpecials, _activeProfileKey.Kind);   // Time
        if (!_condition.RecoverFromCollapse(State.Actors.Player.Stats, rapidHealing, noRegeneration)) return;   // Condition
        State.SkillUses.Record(new DaggerfallSkillUse("medical", DaggerfallSkillUseReason.MedicalRest,
            DaggerfallSkillUseOutcome.Accepted));                                                 // Character
        DeliverFacts();                                                                           // Session
        Presentation.SetOutcome(_condition.AwakeningLine(_definitions.TextPresentation));         // UiProjection
    }

    /// <summary>
    /// The vampire's transformation list: what a ready vampire infection's permanent change does across domains, once
    /// its cinematic has played. Any refusal leaves the infection intact and retryable, as the infection owner asks.
    /// The player wakes in a cemetery of the region with the hostiles banished, fourteen days later after dusk, a
    /// vampire of the infection region's clan, and is told so.
    /// </summary>
    private DaggerfallInfectionConsumption BecomeVampire(DaggerfallInfectionTransition transition)
    {
        // The infection region remains the clan input even if the player travelled while incubating the disease.
        if (!_vampirism.TryClan(transition.InfectionRegion, out int clan, out string? unavailable))
            return new(false, unavailable);                                                       // Afflictions
        if (_sites.AwakenInCemetery(transition.InfectionRegion,
                count => _vampirism.CemeteryIndex(transition.Instance, count)) is { } refused)
            return new(false, refused);                                                           // Interiors
        _roster.BanishHostiles();                                                                 // Actors
        // Synthetic time uses the existing calendar fan-out without an encounter request, and like the
        // donor's raised clock it charges no per-minute fatigue loss.
        AdvanceQuestTime(_vampirism.AwakeningSeconds, idleFatigue: false);                        // Time
        if (!_vampirism.Become(transition, clan)) return new(false, "A racial override is already active.");   // Afflictions
        Presentation.SetOutcome(_definitions.TextPresentation.Resolve(
            new(DaggerfallTextKind.Resource, "401"), CurrentTextContext()).Text);                 // Text, UiProjection
        return new(true, null);
    }

    /// <summary>
    /// A text action the dungeon's graph runs (the graph's text action input): Text resolves it at the action's
    /// activation count, a door warning's trespass turns the enemies, the text goes up over what is up, and the graph
    /// takes the outcome. Null for an action that is no text.
    /// </summary>
    internal DaggerfallDungeonActionExecution? ExecuteDungeonTextAction(DaggerfallDungeonActionDefinition action)
    {
        if (!DaggerfallDungeonText.Shows(action)) return null;                                     // Text
        ulong count = DungeonActions.ActivationCount(action.Id);                                    // Interiors
        DaggerfallDungeonTextActionResult result = DungeonText.Execute(action, count, CurrentTextContext());   // Text
        if (result.ApplyDoorTrespass) _enemyBehavior.MakeActiveEnemiesHostile();                    // Actors
        DungeonText.Show(result.Projection);                                                        // Text
        return DaggerfallDungeonActions.TextExecution(action.Id, result);                           // Interiors
    }

    /// <summary>
    /// Walking in by an exterior building's door: the entrance plans it (a refusal, the greeting read first, or the
    /// interior and whether entering is a crime), the crime's witnesses are asked before the player goes in, the
    /// building is entered (on the loading screen when slow work is staged, once the door has been seen to open) and only an accepted entry reports the
    /// break-in or trespass. Null for a door that enters no building.
    /// </summary>
    private DaggerfallActivationOutcome? EnterExteriorBuilding(DaggerfallRdbDoorId door, DaggerfallDoorForce? force, bool skipGreeting)
    {
        DaggerfallSiteProfiles profiles = _sites.Profiles ?? throw new InvalidOperationException("Site profiles have not been admitted.");
        if (Entrance.Plan(_doors, door, force, skipGreeting, _activeProfileKey, profiles) is not { } plan) return null;   // Interiors
        if (plan.Greeting is { } greeting) DungeonText.Greet(greeting);                          // Text
        if (plan.Outcome is { } said) return said;
        _doors.ShutBehind(door);                                                                  // Exterior
        // The loading screen would cover the door, so the player goes in once it has swung (EnterOpenedDoor).
        if (StagesSlowWork && Entrance.HoldWhileOpening(_doors, door, force)) return new(true, "The door swings open.");   // Interiors
        var witnesses = plan.Crime is not null ? Crimes.QueryWitnesses() : DaggerfallCrimeWitnessEvidence.NotQueried;   // Society
        // Capture live witness classifications (city watch, guards, family, guild, disposition) BEFORE TryEnterBuilding
        // unloads the exterior scene's actors and actor definitions.
        var capturedWitnesses = plan.Crime is not null ? Crimes.CaptureWitnessObservations(witnesses) : null;   // Society
        DaggerfallCrimeVictimContext? victim = plan.Crime is not null ? ExteriorDoorVictimContext(door) : null;   // Society
        DaggerfallSiteAnchor landing = BuildingLanding(plan.Inside!, door);                       // Interiors
        if (StagesSlowWork)
        {
            // The interior is already read (its rules decided the entry), so admitting it is the one slow phase.
            string place = Entrance.Name(_doors, door, _activeProfileKey.Site) ?? "the building";
            StageWorldChange($"Entering {place}", [new($"Entering {place}", () =>
            {
                if (!_sites.TryEnterBuilding(plan.Destination, landing)) Presentation.SetOutcome("The building entrance cannot be used.");   // Interiors, its line UiProjection
                else if (plan.Crime is { } crime) Crimes.ReportEntry(crime.Owner, crime.Region, force, witnesses, victim, capturedWitnesses);   // Society
            })], error => error.Message);
            return new(true, "You pass through the building entrance.");
        }
        if (!_sites.TryEnterBuilding(plan.Destination, landing))                                  // Interiors
            return new(false, "The building entrance cannot be used.");
        if (plan.Crime is { } entered) Crimes.ReportEntry(entered.Owner, entered.Region, force, witnesses, victim, capturedWitnesses);   // Society
        return new(true, "You pass through the building entrance.");
    }

    /// <summary>The greeting is read: its text closes and the entry it held goes ahead.</summary>
    private void ContinueBuildingEntry()
    {
        var held = Entrance.TakeHeldEntry();                                                      // Interiors
        DungeonText.CloseGreeting();                                                              // Text
        if (held is { } entry && EnterExteriorBuilding(entry.Door, entry.Force, skipGreeting: true) is { } result)
            Presentation.SetOutcome(result.Message);                                              // UiProjection
    }

    /// <summary>The door the player is going in by has swung open: the entry it held goes ahead.</summary>
    private void EnterOpenedDoor()
    {
        if (StagesSlowWork && State.PlayerControl.Position is { } player && Entrance.TakeOpened(_doors, player) is { } entry
            && EnterExteriorBuilding(entry.Door, entry.Force, skipGreeting: true) is { } result)   // Interiors
            Presentation.SetOutcome(result.Message);                                              // UiProjection
    }

    /// <summary>
    /// One use of what the player aims at. Returning true means contextual activation owned the input, even when no
    /// object was eligible, so callers never fall through to an unrelated use path.
    /// </summary>
    private bool TryActivateContextual(LookReceipt look)
    {
        if (Activation.Module is null) return false;
        _playtest.ObserveUse(_latestSimulationStep ?? 0);                                         // Developer
        DaggerfallActivationOutcome outcome = Activation.Activate(look, out string? refusal)!;    // Interiors
        _playtest.ObserveUseRefusal(refusal);                                                     // Developer
        if (refusal is not null) InputRefusals.Refused("Use", DaggerfallInputRefusals.Words(refusal));   // Character
        _activationPresentation.Report(outcome);                                                  // UiProjection
        Presentation.SetOutcome(outcome.Message);                                                 // UiProjection
        return true;
    }

    /// <summary>A swing that reaches no creature bashes the shut door it strikes, and says so.</summary>
    private void TryBashDoorWithSwing(LookReceipt look)
    {
        if (Activation.BashWithSwing(look, State.Kit.Targeting.LastEvidence?.SelectedTargetId is not null) is not { } outcome) return;   // Interiors
        _activationPresentation.Report(outcome);                                                  // UiProjection
        Presentation.SetOutcome(outcome.Message);                                                 // UiProjection
    }

    /// <summary>A pick or a bash on a door's lock: the lock, what it means to the law, then the incident's notice.</summary>
    private DaggerfallActivationOutcome ForceLock(DaggerfallRdbDoorId door, DaggerfallDoorForce force)
    {
        DaggerfallLockAttempt attempt = Locks.Force(_doors, door, force, _activeProfileKey);      // Interiors
        Crimes.ObserveLock(attempt.Decision, attempt.Operation, _doors.IdentityOf(door), _activeProfileKey.Site.Region,
            ExteriorDoorVictimContext(door));   // Society
        Locks.Publish(attempt);                                                                   // Interiors
        return attempt.Outcome;
    }

    private DaggerfallCrimeVictimContext? ExteriorDoorVictimContext(DaggerfallRdbDoorId door)
    {
        if (_doors.ExteriorBuildingOf(door) is not { } buildingId)
            return null;
        int? factionId = null;
        int? buildingType = null;
        string? locationName = null;
        if (_site.TryFind(_activeProfileKey.Site, out DaggerfallSiteRecord? location))
        {
            locationName = location.Name;
            if (location.Exterior?.Buildings.TryGetValue(buildingId, out DaggerfallSiteBuildingSource? source) == true)
            {
                buildingType = source.Source.BuildingType;
                if (source.Source.FactionId > 0)
                    factionId = source.Source.FactionId;
            }
        }
        string? buildingFamilyId = buildingType is int bt
            && (DaggerfallHouseholds.IsResidenceOrFamilyShop(bt) || DaggerfallHouseholds.IsTavern(bt))
                ? DaggerfallHouseholds.BuildingHouseholdId(_activeProfileKey.Site, buildingId.BlockX, buildingId.BlockY, buildingId.Index)
                : null;
        return new DaggerfallCrimeVictimContext(
            FactionId: factionId,
            BuildingKey: $"{buildingId.BlockX}/{buildingId.BlockY}/{buildingId.Index}",
            FamilyId: buildingFamilyId,
            Region: _activeProfileKey.Site.Region,
            Location: locationName,
            BuildingType: buildingType);
    }

    /// <summary>
    /// The weather's list where the player stands: the exterior ground's season and wetness, the shelter overhead, how
    /// far the camera draws, the horizon shown or hidden, then the weather's presentation. The update, a site's
    /// activation, a client's first publication and an arrival's ground wait reach it.
    /// </summary>
    /// <summary>The lamps near the player flicker as <paramref name="elapsed"/> seconds of play pass: the active site's, and a neighbouring town's.</summary>
    private void FlickerLamps(double elapsed)
    {
        if (State.PlayerControl.Position is not { } feet) return;
        Vector3 eye = feet.ToVector() + (Vector3.UnitY * _tuning.Camera.EyeHeight);
        _sites.Projection.Lighting.Flicker(eye, elapsed);                                         // Scene
        _exterior.FlickerResidentLamps(eye, elapsed);                                             // Exterior
    }

    private void SyncWeatherContext(double seconds = 0, bool playing = false)
    {
        if (State.PlayerControl.Position is not { } position) return;
        Vector3 player = position.ToVector();
        bool outside = _sites.Projection.Inputs.ProfileKind == DaggerfallWorldProfileKind.Exterior;
        if (outside)
            _exterior.SetExteriorSeason(_time.Calendar.Season == DaggerfallSeason.Winter
                ? DaggerfallExteriorSeason.Winter : DaggerfallExteriorSeason.Summer,
                climate => LocalWeather.State.ForClimate(climate) is DaggerfallWeatherKind.Rain or DaggerfallWeatherKind.Thunder);   // Exterior
        bool sheltered = outside && _spatial.CastRay(player + Vector3.UnitY * _tuning.Camera.EyeHeight,
            Vector3.UnitY, _tuning.Ambient.ShelterProbeHeight,
            _exterior.CharacterEnvironment(State.PlayerControl.Motion)).Present;                  // Scene
        _camera.DrawOutTo(outside ? _tuning.Horizon.DrawnMetres : null);                          // Scene
        if (outside && _exterior.ActiveExteriorOrigin is { } origin)
        {
            if (_exterior.PlacedNatureIfChanged(origin) is { } placed) _horizon.PlaceNature(placed);   // Exterior
            _horizon.Show(_spatial.Session, origin, player, _time.Calendar.Season == DaggerfallSeason.Winter,
                _sites.Projection.Lighting.SkyLight / _tuning.SiteLighting.ViewFull, DaggerfallMoons.LitBySlot(_time.Calendar.Sky),
                LocalWeather.Conditions, _time.AbsoluteGameSeconds / (DaggerfallCalendar.SecondsPerMinute * DaggerfallCalendar.MinutesPerHour), LocalWeather.Current is DaggerfallWeatherKind.Sunny or DaggerfallWeatherKind.Cloudy or DaggerfallWeatherKind.Overcast,
                !_classicArt, _exterior.GroundLayers, _exterior.FloraLook);                        // Exterior
            _horizon.AdvanceSea((float)seconds);                                                  // Exterior: advance ocean wave clock for swimming samples
            // The travel map's land streams hidden about the player, so it stands when the map opens.
            DaggerfallTravelMapPixel here = MapPosition.Position();                               // Travel
            (double mapX, double mapZ) = DaggerfallOverlandView.Metres(here.X + .5, here.Y + .5);
            _overland.Prepare(mapX, mapZ, _time.Calendar.Season == DaggerfallSeason.Winter);   // Travel
        }
        else _horizon.Hide();                                                                     // Exterior
        DaggerfallSiteProjection site = _sites.Projection;
        DaggerfallWeatherConditions conditions = LocalWeather.Conditions;
        _interiorLook.Sync(site.Inputs, site.Lighting, site.Appearance, _weatherPresentation, _viewLight, _time.Calendar.Sky,
            player, _overland.Open, _site.ActiveSite?.DungeonType, TryCurrentInteriorBuildingType(),
            Options.InteriorExtrude, Options.InteriorExtrudeTuning,
            Options.ExteriorExtrude); // Scene
        _people.LightFor(site.Inputs.ProfileKind);                                                // Developer
        _enemySplats.LightFor(site.Inputs.ProfileKind);                                           // Developer
        (double weatherX, double weatherZ) = LocalWeather.WorldMetres;
        if (outside) LocalWeather.State.ShowAt(weatherX, weatherZ);                               // Exterior
        _weatherPresentation.Update(site.Inputs, site.WorldOffset, site.Lighting, site.Appearance, _time.Calendar.Sky,
            _tuning.Weather.Daylight(_time.Calendar, conditions.Kind), _tuning.Weather.Sunlight(_time.Calendar.Season, conditions.Kind),
            LocalWeather.Climate, conditions,
            LocalWeather.SkyVariant, player, sheltered, seconds, playing, _horizon.FogDensity, !_classicArt,
            _overland.Open ? (float)_overland.Haze(LocalWeather.State.ForClimate(Expedition.Policy.Climate(Expedition.Party))) : null,
            LocalWeather.State.CurrentGameSeconds, weatherX, weatherZ); // Scene
    }

    /// <summary>
    /// The entry's list: a quick entry goes straight to play; otherwise the opening cinematic starts, and a start that
    /// fails says why on the outcome line.
    /// </summary>
    public EntryScreenStartupResult StartEntry()
    {
        if (_definitions.NewGame.QuickEntry) return EntryScreenStartupResult.ReadyForPlay;                      // Content
        EntryScreenStartupResult result = _openingCinematics.Start();                                            // Scene
        if (result == EntryScreenStartupResult.Failed)
            Presentation.SetOutcome(_openingCinematics.Failure?.Failure ?? "The opening cinematic could not start.");   // UiProjection
        return result;
    }

    /// <summary>Whether the opening cinematic has ended and play may begin, taken once.</summary>
    public bool TakeEntryReadyForPlay() => _openingCinematics.TakeReady();                                      // Scene

    /// <summary>The arrest's list: the watch halts the player, who lets go of the controls and the open menu.</summary>
    private void Arrest(DaggerfallLegalResponseSave response)
    {
        Law.Arrest(response);                                                                     // Society
        _input.Neutralize();                                                                      // Character
        _interactions.SetMenuOpen(false);                                                         // Interiors
        _appearance.PlayGameplaySound(456, "guard-halt");                                         // Scene
        Presentation.SetOutcome("Halt! The city watch demands your surrender.");                  // UiProjection
    }

    /// <summary>Talking to a guard of the player's case surrenders to it.</summary>
    private DaggerfallActivationOutcome SurrenderToGuard(long actor)
    {
        if (!Law.IsGuard(actor)) return new(false, "This guard is not handling your case.");    // Society
        Arrest(Law.Current!);
        return new(true, "The guard offers to accept your surrender.");
    }

    /// <summary>A choice on the legal modal: the law admits it, and what it leaves follows.</summary>
    internal void ChooseLegal(string revision, string choice)
    {
        if (Law.Choose(revision, choice) is not { } chosen) return;                              // Society
        switch (chosen.Step)
        {
            case DaggerfallLegalStep.Resisted:
                _input.Neutralize();                                                              // Character
                Presentation.SetOutcome(chosen.Line!);                                            // UiProjection
                break;
            case DaggerfallLegalStep.Surrendered: BeginCourt(chosen.Response); break;
            case DaggerfallLegalStep.SentenceAccepted: ApplyCourtSentence(chosen.Response); break;
            case DaggerfallLegalStep.PrisonContinued: ServePrison(chosen.Response); break;
        }
    }

    /// <summary>The court's list: the player is brought low and stands before the court where it releases them.</summary>
    private void BeginCourt(DaggerfallLegalResponseSave response)
    {
        DaggerfallWorldProfileKey destination = Law.CourtReleaseProfile();                        // Society
        if (!RelocateCourtPlayer(destination, out string? failure))                               // Travel, Interiors
        {
            Presentation.SetOutcome(failure!);                                                    // UiProjection
            return;
        }
        State.Actors.Player.Stats.GetTrack(TrackId.Parse("health")).SetCurrent(1);                // Character
        _ = Law.BeginCourt(response, destination);                                                // Society
    }

    /// <summary>The judgment's list: a conviction takes the fine and the stolen property, then the sentence is served.</summary>
    private void ApplyCourtSentence(DaggerfallLegalResponseSave response)
    {
        var sentence = Law.FitSentence(response);                                                 // Society
        if (sentence.Outcome == DaggerfallCourtOutcome.Convicted)
        {
            State.Currency.TrySpendGold(checked((ulong)sentence.Fine));                           // Economy
            ConfiscateStolenProperty();                                                           // Items, Magic
        }
        response = Law.Imprison(response, sentence);                                              // Society
        if (sentence.PrisonDays == 0) ServePrison(response);
    }

    /// <summary>
    /// Prison's list: the sentence's time passes; once it is served the player is released where the court said before
    /// the case closes and the guards leave, so a failed move leaves the case open and reports why.
    /// </summary>
    private void ServePrison(DaggerfallLegalResponseSave response)
    {
        if (Law.AdvancePrison(response) is not { } released) return;                              // Society, passing time
        if (!RelocateCourtPlayer(released.Profile.Require(), out string? failure))                // Travel, Interiors
        {
            Presentation.SetOutcome(failure!);                                                    // UiProjection
            return;
        }
        Law.CompleteRelease(released);                                                            // Society
        foreach (long id in released.Guards)
        {
            if (_roster.Dynamic.ContainsKey(id))
            {
                if (State.Actors.TryGet(id, out _)) _roster.RemoveQuestActor(id);                 // Actors
                else RetireDetachedActor(id);                                                     // Session
            }
            else if (State.Actors.TryGet(id, out ActorState? calmGuard))
            {
                calmGuard.Actor.Get<Modules.Behavior.DaggerfallEnemyPerceptionMemory>().SetForcedHostile(false);
            }
            else
            {
                RetireDetachedActor(id);                                                          // Session
            }
        }
        // Out of the cell the light counts again, so magic that needs it refills to its whole maximum.
        RefreshPassiveMagery();                                                                   // Character
        foreach (string id in new[] { "health", "fatigue", "stamina", "magicka" })
        {
            var track = State.Actors.Player.Stats.GetTrack(TrackId.Parse(id)); track.SetCurrent(track.Maximum.Value);   // Character
        }
        Law.ReopenPending(released.Region);                                                       // Society
        _input.Neutralize();                                                                      // Character
        Presentation.SetOutcome(DaggerfallLaw.CourtReleaseText(released.Sentence!.Outcome));      // UiProjection
    }

    /// <summary>
    /// Places the player at the location's entrance, as the donor's <c>PositionPlayerAtLocationEntrance</c> does:
    /// an exterior receives them from a random side (at a city, its nearest start marker); a profile that is not
    /// an exterior receives them at its start or authored anchor. Returns false with a clear message if no arrival
    /// exists or the move fails.
    /// </summary>
    private bool RelocateCourtPlayer(DaggerfallWorldProfileKey destination, out string? failure)
    {
        failure = null;
        DaggerfallSiteProfile profile;
        if (destination == _activeProfileKey)
            profile = _sites.Projection.Inputs;
        else if (_sites.Profiles?.TryGet(destination, out DaggerfallSiteProfile found) == true)
            profile = found;
        else
        {
            failure = $"The court release destination '{destination.LogicalId}' is unavailable.";
            return false;
        }
        DaggerfallSiteAnchor arrival;
        if (profile.ProfileKind == DaggerfallWorldProfileKind.Exterior && profile.Site is not null)
            arrival = MapPosition.Landing(profile, null, $"court:{destination.LogicalId}:{_time.Calendar.MinuteNumber}");   // Travel
        else if (profile.Project.PlayerPosition is WorldPoint entrance)
            arrival = new("court-release", entrance, 0, 0);
        else if (profile.Anchors.TryGetValue(DaggerfallLocationAssembly.StartAnchor, out DaggerfallSiteAnchor? start))
            arrival = start;
        else if (profile.Anchors.Count > 0)
            arrival = profile.Anchors.Values.OrderBy(anchor => anchor.Id, StringComparer.Ordinal).First();
        else
        {
            failure = $"The court release destination '{destination.LogicalId}' has no arrival point.";
            return false;
        }
        try
        {
            if (_sites.TryRelocatePlayer(destination, arrival)) return true;                      // Interiors
            failure = $"Could not move to the court release destination '{destination.LogicalId}'.";
            return false;
        }
        catch (Exception error)
        {
            failure = $"Could not move to the court release destination '{destination.LogicalId}': {error.Message}";
            return false;
        }
    }

    /// <summary>
    /// The court's confiscation: the player's stolen items and stacks are destroyed and their equipment let go. A quest
    /// item stays: it is its quest's, and only the quest takes it from the player.
    /// </summary>
    private void ConfiscateStolenProperty()
    {
        var before = State.Equipment.Read();                                                      // Items
        var inventory = State.Inventory.Read();
        var removed = inventory.UniqueItems.Where(item => State.ItemInstances.RequireUnique(State.Inventory.GetDurableItemId(item.Entity).Value)
            is { Stolen: true, QuestId: null }).ToArray();
        foreach (var item in removed) _itemLifetime.DestroyUnique(State.Inventory.GetDurableItemId(item.Entity).Value);
        foreach (var stack in State.ItemInstances.StackItems.Where(value => value.Owner == DaggerfallItemOwner.Player
            && value.Metadata is { Stolen: true, QuestId: null }).ToArray())
            _itemLifetime.ConsumeStack(stack.Owner, stack.Stack);
        _equipmentMoves.NotifyRemoved(before, before.Assignments.Where(value => removed.Any(item => item.Entity.Value == value.Item.EntityId)).Select(value => value.Item).DistinctBy(value => value.EntityId).ToArray());
        State.HeldEnchantments.Refresh();                                                         // Magic
    }

    /// <summary>
    /// The guild teleport's offer: the expedition map opens on the player to choose a place, free, while the Mages Guild
    /// still grants it to the player through this provider.
    /// </summary>
    private DaggerfallGuildProviderResult OpenGuildTeleport(DaggerfallServiceProvider provider)
    {
        string offer = Expedition.OfferGuildTeleport(provider.NpcId, () => State.ConcreteGuildServices.Evaluate(
            DaggerfallConcreteGuildCatalog.MagesFactionId, DaggerfallConcreteGuildService.Teleport,
            checked((int)_time.Calendar.DayNumber), new(provider)).CanUse, MapPosition.Position());   // Travel, asking Society
        _hud.RequestTravelPlaces();                                                               // UiProjection
        return new(true, DaggerfallGuildProviderDenial.None, offer);                              // Society
    }

    /// <summary>
    /// The expedition map's opening, wherever the player is, as the classic travel map opens: outdoors the party stands
    /// on the map where the player does (aboard their ship on its deck); indoors, near enemies or with an encounter on its
    /// way, the map only shows where the player is and says why they cannot set out. A map a save left open is already up.
    /// </summary>
    internal void OpenExpedition()
    {
        if (State.Actors.Player.IsDefeated) { Presentation.SetOutcome("You cannot travel while defeated."); return; }   // UiProjection
        string? held = _activeProfileKey.Kind != DaggerfallWorldProfileKind.Exterior ? "Leave the building or dungeon before travelling."
            : _encounters.HasPending(_activeProfileKey.LogicalId) ? "Something approaches. Move or turn to let the encounter arrive before travelling."
            : _senses.EnemyNearby() ? "Nearby enemies prevent travel." : null;                  // Actors
        if (held is null)
        {
            _ = OverlandParties.BoardStagedPartyMembers();                                        // Travel, Actors
            _ = OverlandParties.ReleaseDepartingTrafficVisitors(_activeProfileKey, dispatchReturnBand: true); // Travel, Actors
        }
        Expedition.Begin(MapPosition.Position(), State.Transport.OnShip, held);                   // Travel
        if (held is null) ResumeGuardedConvoy();                                                  // Society: a guarded convoy rides on after its ambush (#11182)
        _input.Neutralize(); _locomotion.Neutralize(); NeutralizeGuard();                        // Character, Combat
        _hud.RequestTravelPlaces();                                                               // UiProjection
    }

    /// <summary>
    /// Advances persistent overland bands and autonomous traffic/hostile producers while the expedition map is closed
    /// (inn sleep, dungeon rest, walking on foot, quest time). Slices at 6-hour producer dispatch boundaries so newly
    /// dispatched caravans/pursuit squads advance across the remainder of the elapsed interval without double-stepping.
    /// </summary>
    /// <summary>
    /// Moves the couriers (by their schedules and, off the map, on their persistent bands) and the political board
    /// through an interval: up to each Sunday in it, that Sunday's board turn, then the rest. A courier that reached its
    /// door before its move's Sunday has done so when the board looks, so a long rest or journey plays the board as the
    /// same days lived one at a time would (#11055).
    /// </summary>
    private void AdvanceCouriersAndBoard(DaggerfallCalendar before, DaggerfallCalendar after)
    {
        DaggerfallCalendar reached = before;
        while (PoliticalBoard is { } board && board.NextTurnDay <= after.DayNumber)
        {
            DaggerfallCalendar sunday = DaggerfallCalendar.FromAbsoluteSeconds(board.NextTurnDay * DaggerfallCalendar.SecondsPerDay);
            AdvanceCouriers(reached, sunday);
            foreach (DaggerfallPoliticalNewsItem news in board.AdvanceToDay(board.NextTurnDay, ConditionCounterplay.ConsumeBoardEvents))
                WordSpread.RecordNews(news.EventId, news.Headline, news.Body, news.Origin, news.Minute, news.FactionId); // Society: its news spreading
            if (sunday.ToAbsoluteSeconds() > reached.ToAbsoluteSeconds()) reached = sunday;
            ReconcileGuardLiveryIfAllegianceChanged();                                            // Society, Scene: board Sunday liege-livery swap
        }
        AdvanceCouriers(reached, after);
    }

    private void AdvanceCouriers(DaggerfallCalendar from, DaggerfallCalendar to)
    {
        // The bands go first, so a courier delayed or lost on the road in the interval is so before its schedule is read.
        if (!Expedition.Open)
            AdvanceOffMapOverland(from, to);                                                      // Travel, Actors: persistent bands run off-map too (Q4)
        CourierDispatches.AdvanceToMinute(to.MinuteNumber, checked((int)to.DayNumber));          // Society: board-game couriers by their schedule
    }

    private void AdvanceOffMapOverland(DaggerfallCalendar before, DaggerfallCalendar after)
    {
        long startSec = before.ToAbsoluteSeconds();
        long endSec = after.ToAbsoluteSeconds();
        if (endSec <= startSec) return;

        (double X, double Y) offMapPosition = ResolveOffMapPosition();
        const long dispatchInterval = DaggerfallOverlandTraffic.DispatchIntervalSeconds;
        long firstWindow = (startSec / dispatchInterval) + 1;
        long lastWindow = endSec / dispatchInterval;

        if (lastWindow < firstWindow)
        {
            _ = Expedition.AdvancePersistentBandsOffMap(startSec, endSec, offMapPosition);
            return;
        }

        // Cap per-window interleaving for extreme multi-week jumps while still advancing all elapsed time cleanly.
        const long maxInterleavedWindows = 16;
        long cursorSec = startSec;
        long effectiveFirstWindow = lastWindow - firstWindow + 1 > maxInterleavedWindows
            ? lastWindow - maxInterleavedWindows + 1
            : firstWindow;
        if (effectiveFirstWindow > firstWindow)
        {
            long jumpTo = (effectiveFirstWindow - 1) * dispatchInterval;
            if (jumpTo > cursorSec)
            {
                _ = Expedition.AdvancePersistentBandsOffMap(cursorSec, jumpTo, offMapPosition);
                cursorSec = jumpTo;
            }
        }

        DaggerfallCalendar cursorCal = DaggerfallCalendar.FromAbsoluteSeconds(cursorSec);
        for (long window = effectiveFirstWindow; window <= lastWindow; window++)
        {
            long boundarySec = window * dispatchInterval;
            if (boundarySec > cursorSec)
            {
                _ = Expedition.AdvancePersistentBandsOffMap(cursorSec, boundarySec, offMapPosition);
                cursorSec = boundarySec;
            }
            DaggerfallCalendar boundaryCal = DaggerfallCalendar.FromAbsoluteSeconds(boundarySec);
            _ = OverlandTraffic.Step(cursorCal, boundaryCal, offMapPosition);
            _ = HostileOverlandBands.Step(cursorCal, boundaryCal, offMapPosition);
            cursorCal = boundaryCal;
        }

        if (endSec > cursorSec)
            _ = Expedition.AdvancePersistentBandsOffMap(cursorSec, endSec, offMapPosition);
    }

    private (double X, double Y) ResolveOffMapPosition()
    {
        if (_site.ActiveSite is not null || _activeProfileKey.Kind == DaggerfallWorldProfileKind.Exterior || State.Transport.OnShip)
        {
            DaggerfallTravelMapPixel px = MapPosition.Position();
            return (px.X + 0.5, px.Y + 0.5);
        }
        return Expedition.Position;
    }

    /// <summary>
    /// The expedition map's time for one admitted update: the map passes its stretches through the one calendar, and,
    /// as a rest does once it ends, the skills it used rise and the time increase ends once for the update.
    /// </summary>
    private void AdvanceExpedition(double realSeconds)
    {
        DaggerfallCalendar before = _time.Calendar;
        if (Expedition.Running && Expedition.CanLeave) _autosave.Before(DaggerfallAutosave.Journey);   // Session
        if (Expedition.Advance(realSeconds) <= 0) return;                                         // Travel, through Time
        _ = OverlandTraffic.Step(before, _time.Calendar, Expedition.Position);                    // Travel, Actors
        _ = HostileOverlandBands.Step(before, _time.Calendar, Expedition.Position);               // Travel, Actors
        State.SkillUses.RaiseSkills(_time.Calendar.ToAbsoluteSeconds()); State.LevelUps.BeginIfEligible();   // Character
        CompleteTimeIncrease();                                                                   // Session: the increase's end
    }

    /// <summary>
    /// Entering from the expedition map: at a location's pixel the player arrives at its exterior from the side the party
    /// came; anywhere else they stand over the party's pixel in the nearest location's exterior, its wilderness streamed in
    /// around them. Off the map, a ship is left as a journey's arrival leaves it, and play resumes. A guild teleport takes
    /// the player to its place instead. Staged, the place is read first and entered on the next update.
    /// </summary>
    internal void EnterExpedition()
    {
        if (Expedition.Teleporting) { TeleportFromExpedition(); return; }                       // Session: the teleport, below
        if (Expedition.Entry() is not { } entry)
        {
            Presentation.SetOutcome(Expedition.Message ?? "You cannot enter here.");              // Travel, UiProjection
            return;
        }
        DaggerfallSiteRecord host = Expedition.HostAt(entry.Pixel);                               // Travel
        string place = entry.Location?.Name ?? "the wilds";
        DaggerfallSiteProfile? exterior = null;
        void Read()
        {
            if (_sites.Profiles is not { } admitted || !admitted.TryGet(DaggerfallWorldProfileIds.Exterior(host.Id), out DaggerfallSiteProfile found))
                throw new InvalidOperationException($"You cannot enter {place} from here.");
            exterior = found;
        }
        void Enter()
        {
            DaggerfallSiteAnchor anchor = entry.Location is not null
                ? MapPosition.Landing(exterior!, entry.CameFrom, $"expedition:{entry.Pixel.X},{entry.Pixel.Y}:{_time.Calendar.MinuteNumber}")   // Travel
                : new("expedition", _exterior.ProfilePointAtCell(exterior!, new(entry.Pixel.X, entry.Pixel.Y)),
                    WildYaw(entry), 0F);                                                          // Exterior
            if (!_sites.TryRelocatePlayer(exterior!.ProfileKey, anchor))                          // Interiors
            {
                Presentation.SetOutcome($"You cannot enter {place} from here.");                  // UiProjection
                return;
            }
            if (State.Transport.OnShip)
            {
                // Coming ashore leaves the ship's deck: its stored contents stay aboard, and its land return is retired.
                _ = State.Transport.LeaveShip();                                                  // Travel
                _sites.ClearReturnDestination();                                                  // Interiors
            }
            Expedition.Close();                                                                   // Travel
            SyncVendettaSceneProfile(exterior!.ProfileKey);                                       // Society: reset previous scene signals before arrival emits encounter barks
            Presentation.SetOutcome(entry.Location is null ? "You set out on foot." : $"You arrive at {place}.");   // UiProjection
            _autosave.Ask(DaggerfallAutosave.Arriving);                                           // Session
            OverlandParties.OnEnterSceneFromExpedition(exterior!, _exterior.ProfileToLocal(anchor.Position), anchor.YawRadians);   // Travel, Actors
            _input.Neutralize(); _locomotion.Neutralize(); NeutralizeGuard();                    // Character, Combat
            RequestPanel(DaggerfallPanel.Resume);                                                 // UiProjection
        }
        if (!StagesSlowWork)
        {
            try { Read(); }
            catch (InvalidOperationException failure) { Presentation.SetOutcome(failure.Message); return; }
            Enter();
            return;
        }
        StageWorldChange($"Entering {place}", [new($"Reading {place}", Read), new($"Entering {place}", Enter)],
            error => $"You could not enter {place}: {error.Message}");
    }

    /// <summary>The way a player entering the wilds faces: the party's way, from where it came.</summary>
    private static float WildYaw(DaggerfallExpeditionEntry entry)
    {
        int east = entry.Pixel.X - entry.CameFrom.X, south = entry.Pixel.Y - entry.CameFrom.Y;
        return east == 0 && south == 0 ? 0F : ActorHeading.Yaw(Vector3.Normalize(new(east, 0F, south)));
    }

    /// <summary>
    /// The guild's teleport from the expedition map: once the guild still grants it and a known place is chosen, the
    /// player lands at that place's exterior, the map closes and play resumes.
    /// </summary>
    private void TeleportFromExpedition()
    {
        if (Expedition.TeleportChoice() is not { } choice)
        {
            Presentation.SetOutcome(Expedition.Message!);                                          // Travel, UiProjection
            return;
        }
        bool arrived = _sites.Profiles is { } admitted && admitted.TryGet(DaggerfallWorldProfileIds.Exterior(choice.Place.Id), out DaggerfallSiteProfile destination)
            && _sites.TryRelocatePlayer(destination.ProfileKey,
                MapPosition.Landing(destination, null, $"guild-teleport:{choice.NpcId}:{_activeProfileKey}:{choice.Place.Id}"));   // Travel, Interiors
        if (!arrived)
        {
            Presentation.SetOutcome("The destination could not be reached.");                     // UiProjection
            return;
        }
        Expedition.Close();                                                                       // Travel
        _dialogue?.Close();                                                                       // Dialogue
        NoticeBoardPanel.Close();                                                                 // UiProjection
        _input.Neutralize(); _locomotion.Neutralize(); NeutralizeGuard();                        // Character, Combat
        RequestPanel(DaggerfallPanel.Resume);                                                     // UiProjection
        _autosave.Ask(DaggerfallAutosave.Arriving);                                                // Session
        Presentation.SetOutcome($"The guild teleports you to {choice.Place.Name}.");              // UiProjection
    }

    /// <summary>
    /// Boarding the owned ship's list: Economy refuses or names the deck, the exterior's origin is normalized, the deck
    /// is admitted and the land's return retired before Economy boards through the transport owner, which keeps the
    /// pose to return to.
    /// </summary>
    private DaggerfallTransportActionResult BoardPropertyShip()
    {
        DaggerfallTransportAccessContext context = TransportAccess();                             // Travel
        if (Holdings.BoardingRefusal(context, out DaggerfallWorldProfileKey ship) is { } refused) return refused; // Economy
        _exterior.NormalizeExteriorOrigin();                                                      // Exterior
        DaggerfallWorldProfileKey land = _activeProfileKey;
        DaggerfallTransportPose pose = new(_exterior.ExteriorSiteOriginPosition(State.PlayerControl.Position!.Value), State.PlayerControl.YawRadians, State.PlayerControl.PitchRadians,
            State.PlayerControl.Motion.Stance);
        // Admit the real ship projection before changing transport ownership or return state.
        if (!_sites.TryRelocate(new(ship, "start")))                                              // Interiors
            return new(false, State.Transport.Mode, State.Transport.OnShip, DaggerfallTransportRejection.ShipUnavailableAtSite, "The ship world is unavailable.");
        _sites.ClearReturnDestination();                                                          // Interiors
        return Holdings.Board(context, pose, land);                                               // Economy
    }

    /// <summary>Leaving the owned ship's list: the saved land is readmitted at the saved pose (loading its terrain and standing the player there) before its return relation retires and the transport owner lets the player off.</summary>
    private DaggerfallTransportActionResult LeavePropertyShip()
    {
        if (State.Transport.ShipReturnProfile is not { } land || State.Transport.ShipReturnPose is not { } returnPose)
            return State.Transport.LeaveShip();                                                   // Travel
        // Retire the return relation only after the land projection has actually been readmitted at the boarding pose.
        if (_sites.Profiles?.Contains(land) != true
            || !_sites.TryRelocatePlayerInExteriorOriginFrame(land, new("ship-ashore", returnPose.Position, returnPose.YawRadians, returnPose.PitchRadians, returnPose.Stance)))   // Interiors
            return new(false, State.Transport.Mode, true, DaggerfallTransportRejection.ShipUnavailableAtSite, "The saved land destination is unavailable.");
        _sites.ClearReturnDestination();                                                          // Interiors
        return State.Transport.LeaveShip() with { Relocation = null };                            // Travel
    }

    /// <summary>The site's containers' list: the dungeon's population, then the property containers' stock.</summary>
    private void ReconcilePropertyContainers()
    {
        _dungeonPopulation.Populate(_sites.Projection.Inputs);                                    // Actors
        PropertyLoot.Stock();                                                                     // Economy
    }

    /// <summary>
    /// The transport change's list: what an accepted change of mount or ship does across domains. The ride starts afresh,
    /// the player lets go of a climb, a mount takes the hands and greets its rider, and boarding or leaving a ship moves
    /// the player to the pose the transport owner returned.
    /// </summary>
    private void ApplyTransportChange(DaggerfallTransportActionResult result)
    {
        if (!result.Applied) return;
        State.Transport.Ride.Reset();                                                             // Travel
        _climbing.Detach();                                                                       // Character
        if (!State.Transport.IsOnFoot && !State.Transport.OnShip)
        {
            State.WeaponDrawn = false;                                                            // Combat
            _appearance.PlayGameplaySound(99, "neigh");                                           // Scene
        }
        if (result.Relocation is { } returnPose)
            ApplyRelocation(returnPose.Position, returnPose.YawRadians, returnPose.PitchRadians, returnPose.Stance); // Session
    }

    /// <summary>
    /// The rest's list: one rest choice, applied by the rest owner through <paramref name="advanceTime"/>, then what
    /// it ends in other domains. A caller must not pass time separately before it.
    /// </summary>
    internal DaggerfallRestResult ApplyRest(DaggerfallRestRequest request, DaggerfallRestEligibility eligibility,
        Func<long, DaggerfallRestTimeAdvance> advanceTime, bool rapidHealing = false, bool noRegeneration = false)
    {
        if (eligibility.Allowed) _autosave.Before(DaggerfallAutosave.Rest);                       // Session
        DaggerfallRestResult result = _rest.Apply(request, eligibility, State.Actors.Player.Stats, this, advanceTime,
            rapidHealing, noRegeneration, () => _rest.CharacterTraits(_passives.PlayerSpecials, _activeProfileKey.Kind));   // Time
        if (result.ElapsedSeconds > 0) ReconcileNpcProjection(immediate: true);                   // Actors
        if (result.Accepted && result.ElapsedSeconds > 0)
        {
            if (request.Mode != DaggerfallRestMode.Loiter)
            {
                bool shelteredRest = _activeProfileKey.Kind == DaggerfallWorldProfileKind.Interior;
                double restHours = result.ElapsedSeconds / 3600d;
                _ = OverlandParties.HealPartyMembersForRest(
                    Math.Min(1d, restHours * (shelteredRest ? 0.15d : 0.10d)),
                    fullHeal: request.Mode == DaggerfallRestMode.UntilHealed && result.Interruption == DaggerfallRestInterruption.None);
            }
            CompleteTimeIncrease();                                                               // Session: the increase's end
        }
        RestPanel.Publish(result);                                                                // UiProjection
        Presentation.SetOutcome(result.Message ?? (result.Accepted ? "Rest complete." : "Rest refused."));   // UiProjection
        return result;
    }

    /// <summary>
    /// The ranged flight's list, after sprite impact notices have been consumed: arrows, then spells in flight, then the
    /// facts they made. Each covers every step the update admitted, so a catch-up batch keeps its speed.
    /// </summary>
    private void UpdateRangedFlight(ProductUpdateFacts facts)
    {
        if (_latestUpdateGeneration is not ulong generation || _latestSimulationStep is not ulong simulationStep) return;
        if (facts.AdmittedStepCount == 0) return;
        double fixedDeltaSeconds = facts.FixedDeltaSeconds;
        if (!double.IsFinite(fixedDeltaSeconds) || fixedDeltaSeconds <= 0d)
            throw new ArgumentOutOfRangeException(nameof(facts), "Admitted ranged-flight step time must be finite and positive.");
        _combat.AdvanceRangedFlight(generation, simulationStep, fixedDeltaSeconds * facts.AdmittedStepCount, _placement.CurrentPositions(), _facts);   // Combat
        SpellFlights.Advance(facts, generation, fixedDeltaSeconds);                                // Magic
        DeliverFacts();                                                                           // Session
    }

    /// <summary>A body the player threw has landed: Condition's fall, applied as fall damage.</summary>
    private void ThrownLanding(ActorThrowLanding landing)
    {
        if (State.Actors.TryGet(landing.ActorId, out ActorState thrown)
            && _vitality.ResolveThrownLanding(State.Actors.Player.Actor, thrown.Actor, landing.Distance) is { } fall)   // Condition
            AppendDamage(fall, DaggerfallDamageCause.Fall, 0);                                    // Session
    }

    /// <summary>The options' list: what the player changed in the menu, told to those who keep it rather than read it.</summary>
    private void ApplyOptions()
    {
        _playerTime.Select(Options.ActionDrivenTime);                                             // Time
        _horizon.UseGroundCover(Options.GroundCover.Grows, Options.GroundCover.Distance);         // Exterior
        _horizon.UseSeaWaves(Options.SeaWaves);                                                   // Exterior
    }

    /// <summary>The input's list: one update's input slice, observed by each owner that reads it.</summary>
    private void ObservePlayerInput(ReadOnlySpan<ProductInputEvent> input, ProductUpdateState firstStep)
    {
        _input.Observe(State.PlayerControl, input);                                               // Character
        foreach (var action in firstStep.RequestedActions) _input.Request(action);               // Character
        _locomotion.Observe(DaggerfallLocomotionInput.Read(_input));                              // Character
        _guard.Observe(_input.Edges(DaggerfallInput.Block));                                      // Combat
        PlayerAttack.Clock.Observe(_input.Edges(DaggerfallInput.Attack));                         // Combat
        ObserveCarry();                                                                           // Session: the carry's list, below
    }

    /// <summary>
    /// The carry's list: the carry control going down takes hold of the loose item use would act on (Interiors' focus,
    /// Items' hold), and coming up, or input clearing, lets it go.
    /// </summary>
    private void ObserveCarry()
    {
        foreach (ActionEdge edge in _input.Edges(DaggerfallInput.Carry))                         // Character
        {
            if (edge != ActionEdge.Pressed) LooseItems.Release();                                 // Items
            else if (LooseItems.Carried is null)
            {
                LookReceipt look = _input.ResolveCurrentLook(State.PlayerControl);                // Character
                string? refusal = Activation.Module?.FocusedTarget(State.Actors.Player.Actor.Entity, State.PlayerControl, look)
                    is { Kind: DaggerfallActivationTargetKind.Container } target && LooseItems.Holds(checked((long)target.Identity.Value))
                    ? LooseItems.Grab(checked((long)target.Identity.Value), Hand(look))           // Interiors' focus, Items
                    : "Nothing loose to carry there.";
                if (refusal is null) continue;
                InputRefusals.Refused("Carry", DaggerfallInputRefusals.Words(refusal));           // Character
                Presentation.SetOutcome(refusal);                                                 // UiProjection
            }
        }
    }

    /// <summary>The player's hand as loose items meet it: the eye, the look and Strength.</summary>
    private DaggerfallLooseItemHand Hand(LookReceipt look) => new(_camera.Viewpoint.ToVector(), look.Forward,
        State.Actors.Player.Stats.GetStat(StatId.Parse(DaggerfallMechanicsIds.Strength.Value)).ValueInt);

    /// <summary>How a dropped item leaves the hand: tossed level along the look at the tuning's speed.</summary>
    private Vector3 Toss()
    {
        Vector3 forward = _input.ResolveCurrentLook(State.PlayerControl).Forward;                // Character
        Vector3 level = new(forward.X, 0, forward.Z);
        return level.LengthSquared() < 1e-6f ? Vector3.Zero : Vector3.Normalize(level) * _tuning.LooseItems.DropSpeed;
    }

    /// <summary>
    /// The loose items' list: each loose pile the active site draws (Items' piles, Scene's billboard size) steps as a body
    /// near the player, landing on what collision stands (Exterior), and moves its pile where it comes to rest.
    /// </summary>
    private void StepLooseItems(ProductUpdateFacts facts)
    {
        if (State.PlayerControl.Position is not WorldPoint feet) return;
        List<DaggerfallLooseItem> items = [];
        foreach (DaggerfallGroundContainer pile in _groundContainers.Loose)                      // Items
            items.Add(new(pile.Id, pile.Position.ToVector(), _appearance.GroundSize(pile.Id)));  // Scene: the billboard it is drawn as
        LooseItems.Step((float)(facts.FixedDeltaSeconds * facts.AdmittedStepCount), new(_spatial.Session,
            _engine.Spatial.ReadProjection(new(_spatial.Session)).CollisionRevision,
            id => (float)_groundContainers.Kilograms(id, item => _definitions.RequireItem(new DaggerfallItemId(item))), State.InventoryStore.Revision,
            point => _exterior.CollisionUnknownAt(point) is null,
            (from, to, half) => !_spatial.CastCapsule(from, Math.Max(0, half.Y - half.X), half.X, to - from, ReadOnlyMemory<SpatialEntityCollider>.Empty).Present,
            (id, foot) => _groundContainers.Move(id, WorldPoint.From(foot)), _spatial.CurrentController.Shape.Radius),
            items, feet.ToVector(), Hand(_input.ResolveCurrentLook(State.PlayerControl)));          // Items, with Exterior's collision and Character's spatial queries
        if (LooseItems.TakeNotice() is { } notice) Presentation.SetOutcome(notice);               // UiProjection
    }

    /// <summary>The player is in the air with nothing to hold them up: a jump or a fall, not hovering, swimming or climbing.
    /// Whoever is wedged between steep faces hangs there until they jump, so waiting is up to them.</summary>
    private bool Falling => State.PlayerControl.Motion is { Grounded: false, Wedged: false } && !State.Effects.GrantsLevitation(DaggerfallActorIdentity.PlayerEntityId)
        && !State.Swimming.IsSwimming && !_climbing.IsAttached;

    /// <summary>
    /// Registers every world hold, open screen, player activity and speed change once on Rusty Worlds'
    /// <see cref="RustyWorlds.Time.PlayTime"/> so one place decides both the Engine gameplay rate and why the world is held.
    /// </summary>
    private void ComposePlayerTime()
    {
        RustyWorlds.Time.PlayTime play = _playerTime.Play;
        play.Holds("game paused", () => _mode == ProductMode.Paused);
        play.Holds("game dead", () => _mode == ProductMode.Dead && !_deathScreen.Fading);
        play.Holds("game modal", () => _mode == ProductMode.Modal && !PresentationNeedsTime);
        play.Holds("defeated", () => _mode == ProductMode.Playing && State.Actors.Player.IsDefeated && !PresentationNeedsTime);
        play.Holds("ground still loading", () => _mode == ProductMode.Playing && _groundless && !PresentationNeedsTime);
        play.Holds("the arrival is first shown", () => _mode == ProductMode.Playing && _arrivalUnseen && !PresentationNeedsTime);
        play.Holds("an offer waits for an answer", () => _mode == ProductMode.Playing && !PresentationNeedsTime
            && (Summoning.PendingOffer || State.Quests.PendingOffer is not null));
        play.Holds("the court waits for an answer", () => _mode == ProductMode.Playing && !PresentationNeedsTime && Law.ModalOpen);
        play.Holds("a spell choice is open", () => _mode == ProductMode.Playing && !PresentationNeedsTime
            && (DispelChoice.Pending is not null || IdentifyChoice.Open || CreateItemChoice.Pending is not null));
        foreach (DaggerfallInteractionScreen screen in Enum.GetValues<DaggerfallInteractionScreen>())
        {
            if (!DaggerfallOpenInteractions.HoldsWorld(screen)) continue;
            DaggerfallInteractionScreen captured = screen;
            play.Screen($"{DaggerfallInputRefusals.Words(captured.ToString())} open",
                () => _mode == ProductMode.Playing && !PresentationNeedsTime && _interactions.IsOpen(captured),
                RustyWorlds.Time.Behind.Held);
        }

        play.Takes("presentation", () => PresentationNeedsTime);
        play.Takes("movement", () =>
        {
            CharacterMotion motion = State.PlayerControl.Motion;
            // Ignore numerical controller residue smaller than a centimetre per second.
            return _input.ObservedPlanarIntent != Vector2.Zero || _locomotion.HasPendingJump
                || _locomotion.ObservedInput.JumpHeld
                || (_locomotion.ObservedInput.CrouchHeld && (_spatial.IsVerticalDriven || State.Swimming.IsSwimming))
                || _locomotion.HasPendingStanceChange
                || Falling || new Vector2(motion.ControlledVelocity.X, motion.ControlledVelocity.Z).LengthSquared() > .0001f
                || motion.Given().LengthSquared() > .0001f;
        }, canAct: true);
        play.Takes("player action", () =>
            _playerTime.WorldActionPending || _input.HasPendingActions || _guard.WantsTime || PlayerAttack.Clock.Busy || !_combat.PlayerWeaponReady
            || State.Actors.Player.Attack.ReadyAtStep > _lastObservedSimulationStep
            || _combat.HasPlayerRangedFlight
            || Casting.PendingRangedFlights.Any(flight => flight.CasterId == DaggerfallActorIdentity.PlayerEntityId)
            || _doors.AnyMoving
            || _sites.Projection.Motion.IsMoving);
        play.Changes("strike feel", () => StrikeFeel.TimeRate);
    }

    /// <summary>
    /// Player time's hand-off: updates the latest simulation step and asks Rusty Worlds <see cref="RustyWorlds.Time.PlayTime"/>
    /// for the Engine gameplay rate.
    /// </summary>
    private void UpdatePlayerTime(ProductUpdateFacts facts)
    {
        _lastObservedSimulationStep = facts.SimulationStep;
        if (_playerTime.Update(ActionDrivenPlay))                                                 // Time
            PublishPresentation();                                                                // UiProjection
    }

    /// <summary>
    /// Why the world held this update's input, read directly from Rusty Worlds <see cref="RustyWorlds.Time.PlayTime.HeldBy"/>.
    /// </summary>
    private string WorldHold(bool elapsedSubmitted, bool playing) =>
        elapsedSubmitted ? "time passing"
        : Cinematics?.ActiveSource is not null ? "a cinematic is playing"
        : _playerTime.Play.HeldBy
            ?? (_mode != ProductMode.Playing ? $"game {_mode.ToString().ToLowerInvariant()}"
                : playing ? "world held" : "play not running");

    /// <summary>
    /// The title or a cinematic plays on world time, whatever holds play: its pictures and sound stop with Engine time,
    /// so step-indexed timers age behind a cinematic that plays over the world.
    /// </summary>
    private bool PresentationNeedsTime => _mode == ProductMode.Title || _openingCinematics.IsActive || Cinematics?.ActiveSource is not null
        || _deathScreen.Fading;

    /// <summary>Condition's swimming roll for the player as the session holds them now.</summary>
    private bool SwimmingFatigueApplies(long minute) =>
        _condition.SwimmingFatigueApplies(State.Character.Race.Id, State.Actors.Player.Stats, minute);

    /// <summary>
    /// The quest's end, for its items: the still-quest items the player carries are retired, then the quest's
    /// custody of the rest is released and the held powers are read again from what is still worn.
    /// </summary>
    private void RemoveCarriedQuestItems(string instanceId)
    {
        _itemLifetime.RemoveCarriedQuestItems(instanceId);                                        // Items
        State.QuestItems.RemoveCustody(instanceId);                                               // Quests
        State.HeldEnchantments.Refresh();                                                         // Magic
    }

    /// <summary>
    /// A death's consequences, after the quests' foes heard it (React): the held soul is captured, a dead player's open
    /// identify and item-making choices close, the effects that end on death end, a corpse rests on the floor, dead, and
    /// becomes its loot container, and the kill's rewards are paid. When an actor dies in an unloaded place (#12419),
    /// it keeps its own place's saved coordinates (settling onto its own floor on return) and death reactions record
    /// its own place rather than the player's current loaded place.
    /// </summary>
    private DaggerfallWorldProfileKey? _unloadedDeathPlace;

    private void ReactToDeath(ActorDiedFact died)
    {
        bool inUnloadedPlace = _unloadedDeathPlace is not null;
        DaggerfallWorldProfileKey deathPlace = _unloadedDeathPlace ?? _activeProfileKey;
        if (!inUnloadedPlace && DaggerfallDamageFacts.DealerStood(died.KillerId, died.ActorId, State.Actors, State.PlayerControl) is { } from)
            _enemySplats?.Struck(died.ActorId, from);                                             // Developer: a splat body falls away from the blow
        ItemSouls.CaptureHeldSoul(died);                                                          // Magic
        if (died.ActorId == DaggerfallActorIdentity.PlayerEntityId) { IdentifyChoice.Clear(); CreateItemChoice.Clear(); } // Magic
        DaggerfallMolagBalEffects.EndOnDeath(State.Effects, died.ActorId);                        // Magic
        DaggerfallItemSoulEffects.EndOnDeath(State.Effects, died.ActorId);                        // Magic
        DaggerfallParalysisEffects.EndOnDeath(State.Effects, died.ActorId);                       // Magic
        DaggerfallContinuousDestructionEffects.EndOnDeath(State.Effects, died.ActorId);           // Magic
        DaggerfallConcealmentEffects.End(State.Effects, died.ActorId);                            // Magic
        foreach (var light in State.Effects.Active.Where(effect => effect.Definition.Key == DaggerfallIllusionEffects.LightKey
            && effect.TargetId == died.ActorId).ToArray()) State.Effects.Cancel(light.Instance); // Magic
        // A corpse rests on the floor: a flyer killed in the air, or a walker on a marker above the floor, falls to it.
        // An actor killed while in an unloaded place keeps its own place's coordinates and settles on its own floor on return (#12419).
        if (died.ActorId != DaggerfallActorIdentity.PlayerEntityId && State.Actors.TryGet(died.ActorId, out ActorState fallen))
        {
            if (!inUnloadedPlace)
                fallen.ApplyPose(new ActorPose(_grounding.RestingPosition(fallen.Position), fallen.HeadingYawRadians)); // Actors
            fallen.Activity.Die(died.OriginatingGeneration, died.OriginatingSequence);           // Actors
            if (!inUnloadedPlace)
                _enemyBehavior.ObserveAllyFell(died.ActorId, fallen.Position);                    // Actors: nearby comrades witness the loss in Worlds Courage
            _persistence.RecordActorDeath(fallen, deathPlace,
                inUnloadedPlace ? point => point : point => WorldPoint.From(_exterior.LocalToProfile(point.ToVector()))); // Session: ActorLedger Dead
            State.Quests.ObserveActorDied(died.ActorId);                                          // Quests: evaluate QuestLoss (actor-died) on held Person parts
            DaggerfallSiteRecord? deathSite = inUnloadedPlace
                ? (_site.TryFind(deathPlace.Site, out DaggerfallSiteRecord? unloadedSite) ? unloadedSite : null)
                : _site.ActiveSite;
            OfficeLedger.ReactToDeath(died.ActorId, checked((int)_time.Calendar.DayNumber), deathSite, _time.Calendar.MinuteNumber); // Society: OfficeLedger vacancy window & OfficeChanged
            CourierDispatches.ReactToCourierDeath(died.ActorId, _time.Calendar.MinuteNumber, checked((int)_time.Calendar.DayNumber)); // Society: slain board-game courier
            SocialConsequences.ReactToDeath(died, fallen, _time.Calendar.MinuteNumber);           // Society
            PartyHire.ClearContractOnDeath(died.ActorId);                                         // Dialogue: clear slain hire contract after death/betrayal split
            OverlandParties.ClearStagedPartyOnDeath(died.ActorId);                                // Travel: remove fallen companion portrait & staged role immediately
            FeudVendetta.ObserveActorDied(died.ActorId);                                          // Society: prune slain vendetta aggressor/hunter
            DaggerfallNpc? fallenNpc = State.Npcs.TryGet(died.ActorId, out DaggerfallNpc? regFallen) ? regFallen : null;
            if (!inUnloadedPlace)
                ShopContinuity.ReactToProprietorDeath(
                    died.ActorId, fallenNpc, deathPlace, _sites.Projection.Inputs, checked((int)_time.Calendar.DayNumber)); // Society: shop bereavement & replacement
            Introductions.ObserveActorDied(died.ActorId, died.KillerId == DaggerfallActorIdentity.PlayerEntityId); // Society: void vouches from slain voucher
            if (ConditionCounterplay.ReactToDeath(died, fallen, _time.Calendar.MinuteNumber, checked((int)_time.Calendar.DayNumber)) is { } counterplay)
                Presentation.SetOutcome(counterplay.OutcomeMessage);                              // Society, UiProjection
        }
        _corpseLoot.Create(died);                                                                 // Items
        if (!inUnloadedPlace) RestBodiesPastLimit();                                              // Items: the area's bodies past its limit rest
        _rewards.React(died, _facts);                                                             // Character
    }

    /// <summary>
    /// Corpse handling (#11351): the area's dead bodies drawn as their characters beyond the tuning's limit rest, the
    /// oldest first, as body containers holding their items where they lay; an empty one no quest binds and the roster
    /// can retire is removed. A body that rests keeps its actor, container, durable number and quest meaning.
    /// </summary>
    private void RestBodiesPastLimit()
    {
        DaggerfallBody[] characters = [.. State.Actors.All
            .Where(actor => actor.IsDefeated && !actor.Actor.Has<DaggerfallRestedBody>() && _enemySplats?.DrawsAsCharacter(actor.DurableId) == true
                && actor.Actor.TryGet<CorpseLootComponent>(out _))
            .Select(actor =>
            {
                CorpseLootComponent corpse = actor.Actor.Get<CorpseLootComponent>();
                bool retirable = _roster.Dynamic.ContainsKey(actor.DurableId)
                    || actor.Actor.TryGet<ActorOriginComponent>(out ActorOriginComponent? origin) && origin is not null && !origin.Origin.IsFixedPlacement
                        && origin.Origin.Kind is ActorOriginKind.SeededSlot or ActorOriginKind.CastIndividual;
                return DaggerfallCorpseRest.Body(actor.DurableId,
                    actor.Actor.TryGet<DaggerfallBodyDeath>(out DaggerfallBodyDeath? death) && death is not null ? death.WorldSecond : 0, corpse.HasRegisteredInventory,
                    () => State.Containers.Read(corpse.Owner), State.Quests.BindsActor(actor.DurableId) || !retirable);
            })];
        foreach ((long actorId, DaggerfallBodyRest rest) in DaggerfallCorpseRest.PastLimit(characters, _tuning.Corpses.CharacterLimit))
        {
            if (rest == DaggerfallBodyRest.Removed) _roster.Retire(actorId);
            else State.Actors.Get(actorId).Actor.Add(new DaggerfallRestedBody());
        }
    }

    /// <summary>
    /// A quest's kill of a foe an unloaded site keeps: the foe is brought back as an actor (Actors) with its retained
    /// inventory, corpse and effects (the save boundary), the quest kills it unless it is already dead, the death's facts are
    /// delivered (its consequences complete before the capture), and its site's delta takes the dead foe back; the actor is
    /// unloaded again either way. False while no site keeps the foe: a selected foe not yet placed keeps its command.
    /// </summary>
    private bool KillRetainedQuestFoe(long id)
    {
        var owners = _sites.Deltas.Where(entry => entry.Value.DynamicActors.Any(value => value.EntityId == id)).ToArray(); // Interiors
        if (owners.Length == 0) return false;
        if (owners.Length != 1) throw new InvalidOperationException($"Quest foe {id} has more than one retained site owner.");
        var source = owners[0];
        var saved = source.Value.DynamicActors.Single(value => value.EntityId == id);
        var incoming = new DaggerfallSiteRuntimeDelta([], [saved],
            source.Value.ActorInventories.Where(value => value.EntityId == id).ToArray(),
            source.Value.Corpses.Where(value => value.ActorId == id).ToArray(), [],
            source.Value.Effects.Where(value => value.TargetId == id).ToArray());
        _unloadedDeathPlace = source.Key;
        try
        {
            var materialized = _roster.MaterializeRetainedActor(saved, projectAppearance: false);  // Actors
            _persistence.RestoreSiteDelta(incoming);                                              // Session: the save boundary
            if (!materialized.IsDefeated)
                AppendDamage(_vitality.ResolveQuestDeath(materialized.Actor), DaggerfallDamageCause.Quest, 0); // Quests, its harm Condition's
            DeliverFacts();                                                                       // Session: the facts' reactions
            var updated = _persistence.CaptureDynamicActorDelta(id, saved.Definition);            // Session: the save boundary
            _sites.ReplaceDelta(source.Key, source.Value with                                     // Interiors
            {
                DynamicActors = source.Value.DynamicActors.Select(value => value.EntityId == id ? updated.DynamicActors.Single() : value).ToArray(),
                ActorInventories = [.. source.Value.ActorInventories.Where(value => value.EntityId != id), .. updated.ActorInventories],
                Corpses = [.. source.Value.Corpses.Where(value => value.ActorId != id), .. updated.Corpses],
                Effects = [.. source.Value.Effects.Where(value => value.TargetId != id), .. updated.Effects],
            });
            return true;
        }
        finally
        {
            _unloadedDeathPlace = null;
            _roster.UnloadActor(id);                                                              // Actors
        }
    }

    /// <summary>
    /// A quest actor an unloaded site keeps, brought out at a position: it becomes an actor there (Actors) with its retained
    /// inventory, corpse and effects (the save boundary), and its site's delta lets it go.
    /// </summary>
    private void BringOutRetainedQuestActor(long id, WorldPoint position)
    {
        var owners = _sites.Deltas.Where(entry => entry.Value.DynamicActors.Any(actor => actor.EntityId == id)).ToArray(); // Interiors
        if (owners.Length != 1)
            throw new InvalidOperationException($"Quest actor {id} requires one retained site owner, found {owners.Length}.");
        var source = owners[0];
        var saved = source.Value.DynamicActors.Single(actor => actor.EntityId == id);
        var incoming = new DaggerfallSiteRuntimeDelta([], [saved with { X = position.X, Y = position.Y, Z = position.Z }],
            source.Value.ActorInventories.Where(value => value.EntityId == id).ToArray(),
            source.Value.Corpses.Where(value => value.ActorId == id).ToArray(), [],
            source.Value.Effects.Where(value => value.TargetId == id).ToArray());
        try
        {
            _roster.MaterializeRetainedActor(incoming.DynamicActors.Single());                    // Actors
            _persistence.RestoreSiteDelta(incoming);                                              // Session: the save boundary
        }
        catch { _roster.UnloadActor(id); throw; }                                                 // Actors
        _sites.ReplaceDelta(source.Key, source.Value with                                         // Interiors
        {
            DynamicActors = source.Value.DynamicActors.Where(value => value.EntityId != id).ToArray(),
            ActorInventories = source.Value.ActorInventories.Where(value => value.EntityId != id).ToArray(),
            Corpses = source.Value.Corpses.Where(value => value.ActorId != id).ToArray(),
            Effects = source.Value.Effects.Where(value => value.TargetId != id).ToArray(),
        });
    }

    /// <summary>
    /// The answer to a quest offer: the quest accepts or declines it while its giver still offers it, its line is shown,
    /// and the open conversation reads again whether its people still have work.
    /// </summary>
    internal void AnswerQuestOffer(string identity, bool accept)
    {
        Presentation.SetOutcome(QuestWork.Answer(identity, accept));                              // Quests, its line UiProjection
        _dialogue?.RefreshEligibility();                                                          // Dialogue
    }

    /// <summary>
    /// The summoned hostiles' list: the daedra a failed or refused summoning still owes arrive around the player, one
    /// at a time, while the player is where it was summoned and a clear pose remains.
    /// </summary>
    private void ReconcileSummoningFoes()
    {
        if (Summoning?.Last is not { HostilesRemaining: > 0 } result || result.Profile.Require()!=_activeProfileKey
            || State.PlayerControl.Position is not { } player) return;                         // Quests
        var actor=_definitions.Actors.Values.Single(value=>value.Kind==DaggerfallActorKinds.Monster && value.MobileId==result.HostileMobile);
        if (!_sites.Projection.Inputs.MobileSprites.ContainsKey(result.HostileMobile)) return;  // Scene
        while (Summoning.Last is { HostilesRemaining: > 0 } pending)                            // Quests
        {
            if (!_placement.TrySpawnPose($"summoning:{pending.Sequence}:foe:{pending.Spawned.Length}","daggerfall.daedric-summoning",actor.Id.Value,player,
                pending.Refusal ? 8 : 4,64,out ActorPose pose)) return;                          // Actors
            long id=_roster.Spawn(actor.Id.Value,pose); _enemyBehavior.MakeHostile(id);          // Actors
            Summoning.Spawned(id);                                                              // Quests
        }
    }

    /// <summary>
    /// The conjured items' list: every conjured item whose minute has come is retired from the one admitted calendar and
    /// the canonical inventories, then the held powers are read again from what is still worn.
    /// </summary>
    private void ExpireConjuredItems()
    {
        _itemLifetime.ExpireConjured(_time.Calendar.MinuteNumber);                               // Items
        State.HeldEnchantments.Refresh();                                                         // Magic
        // Inactive deltas stay coherent while suspended. The site's existing materialization
        // restores their effects and stat sources before this same live sweep releases them.
    }

    /// <summary>Who stands in the active site after a change: canonical questor actors, then the town's source population.</summary>
    internal void ReconcileNpcProjection(bool immediate = false)
    {
        _roster.ReconcileQuestActors(_sites.Projection.Inputs, _appearance, _exterior.ActiveLocationLoaded,
            point => _exterior.ProfileToLocal(point),
            id => State.Quests.IsEscortWithParty(id)
                || (State.ActorLedger.TryGet(id, out ActorLedgerEntry? entry) && entry?.Location?.Kind == ActorLocationKind.WithParty),
            point => WorldPoint.From(_exterior.LocalToProfile(point.ToVector())));  // Actors
        Population.Reconcile(immediate);                                                          // Actors
        if (immediate && _sites.Projection.Inputs.ProfileKind == DaggerfallWorldProfileKind.Interior)
            ReconcileInteriorScheduleCatchUp(_sites.Projection.Inputs, _appearance);              // Society/Actors
        else if (_sites.Projection.Inputs.ProfileKind == DaggerfallWorldProfileKind.Interior)
            ReconcileHomeNightRoutine(_sites.Projection.Inputs, _appearance, immediate: false);   // Society
    }

    /// <summary>
    /// A fact's list: who hears a delivered fact, in this order. The quests' foes hear harm and death first, before a
    /// death's consequences (<see cref="ReactToDeath"/>) run; presentation hears last.
    /// </summary>
    private void React(IProductFact fact)
    {
        State.Quests.ObserveFoeFact(fact);                                                        // Quests
        _playtest.ObserveFact(fact);                                                              // Developer
        if (fact is AttackRejectedFact rejected) PlayerAttack.ObserveRejection(rejected);         // Combat
        EnemyBehavior.Trace.Observe(fact);                                                        // Developer
        if (fact is ActorDamagedFact { ActorId: DaggerfallActorIdentity.PlayerEntityId, ActualHealthLost: > 0 } hurt)
            _appearance.ReactPlayerHurt(hurt, State.Character.Race.Id, State.Character.Identity.Gender == DaggerfallCharacterGender.Female,
                State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Maximum.Value);   // Scene
        FeelBlow(fact);                                                                           // Combat: the blow's list, below
        if (fact is DamageAppliedFact { SourceActorId: DaggerfallActorIdentity.PlayerEntityId } dealt)
            RationConvoys.Struck(dealt.TargetActorId);                                            // Society: who the player hurt in a convoy fight (#11181)
        if (fact is AttackHitFact hit)
        {
            Crimes.ObserveHit(hit);                                                               // Society
            DaggerfallConcealmentEffects.AfterPhysicalHit(State.Effects, hit);                    // Magic
            if (hit.AttackerId == DaggerfallActorIdentity.PlayerEntityId && hit.TargetId != hit.AttackerId)
                ReactToAttack(hit.AttackerId, hit.TargetId);                                      // Session: the attack's list, below
            if (hit.AttackerId == DaggerfallActorIdentity.PlayerEntityId && State.PlayerControl.Position is WorldPoint noisePos)
                HomeNightRoutine.NotifyInteriorNoise(noisePos, 14f, _sites.Projection.Inputs, _sites.Projection.Lighting, _appearance, _time.Calendar.Sky);   // Society
        }
        if (fact is ActorDiedFact died) ReactToDeath(died);                                       // Session: the death's list, below
        if (fact is MagicEffectFact magic)
            _appearance.ReactEffectOutcome(magic.Outcome, State.Actors, State.PlayerControl.Position,
                _latestUpdateGeneration ?? 1UL, _latestSimulationStep ?? 1UL);                    // Scene
        if (fact is SpellCastFact cast)
        {
            _appearance.ReactSpellCast(cast, State.Actors, State.PlayerControl.Position);        // Scene
            if (cast.CasterId == DaggerfallActorIdentity.PlayerEntityId && State.PlayerControl.Position is WorldPoint castPos)
                HomeNightRoutine.NotifyInteriorNoise(castPos, 12f, _sites.Projection.Inputs, _sites.Projection.Lighting, _appearance, _time.Calendar.Sky);   // Society
        }
        if (fact is AttackMetBoneFact met) _enemySplats?.Met(met.TargetId, met.Bone);             // Developer: the bone a blow met, for the body's reaction
        if (fact is ActorDamagedFact { ActualHealthLost: > 0 } harmed && harmed.ActorId != DaggerfallActorIdentity.PlayerEntityId
            && DaggerfallDamageFacts.DealerStood(harmed.SourceActorId, harmed.ActorId, State.Actors, State.PlayerControl) is { } stood)
            _enemySplats?.Hurt(harmed.ActorId, stood, null);                                     // Developer: a splat body reacts from the blow's side
        _appearance.UpdateRightHandEquipment(State.Equipment.Read(), State.WeaponDrawn);         // Scene
        DaggerfallSiteAppearance.ReactAcross(_sites.Appearances, _appearance, fact, State.Actors);   // Scene
        _outcomes.React(fact);                                                                    // UiProjection
    }

    /// <summary>The blow's list: what a fight's facts do to the drawn view, the arms and world time.</summary>
    private void FeelBlow(IProductFact fact)
    {
        const long player = DaggerfallActorIdentity.PlayerEntityId;
        double Health() => State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Maximum.Value;
        switch (fact)
        {
            case PlayerAttackMotionFact motion: StrikeFeel.Begin(motion); break;
            case PlayerCastMotionFact cast: StrikeFeel.Begin(cast); break;
            case PlayerAttackRestFact: StrikeFeel.Rest(); break;
            case ActorStruckFact struck: StrikeFeel.Landed(struck); break;
            case AttackNegatedFact { AttackerId: player, EnemyAttack: false } or AttackRejectedFact { Reason: AttackRejection.InsufficientWeaponMaterial }: StrikeFeel.Turned(); break;
            case BlowMetGuardFact met: StrikeFeel.Guarded(met.AttackerId, met.Answer); break;
            case PlayerGuardBrokeFact: StrikeFeel.GuardBroke(); break;
            case AttackNegatedFact { TargetId: player } turned: StrikeFeel.Taken(turned.AttackerId, 0d, Health()); break;
            case AttackHitFact { TargetId: player } hit when hit.AttackerId != player: StrikeFeel.Taken(hit.AttackerId, hit.ActualHealthLost, Health()); break;
        }
    }

    /// <summary>Delivers the facts appended so far, each to <see cref="React"/>; reentrant appends wait for the next delivery.</summary>
    private void DeliverFacts()
    {
        _facts.Deliver(React);                                                                    // Session
    }

    /// <summary>A spell's attack: Society's crime first, then the attack's list.</summary>
    private void ReactToSpellAttack(long caster, long target, string bundle)
    {
        bool killed = State.Actors.TryGet(target, out var actor) && actor.IsDefeated;
        Crimes.ObserveAttack(caster, target, $"spell-attack:{bundle}:{caster}:{target}:{(killed ? "death" : "attack")}");   // Society
        ReactToAttack(caster, target);                                                            // Session: the attack's list, below
    }

    /// <summary>
    /// An attack's list: the attacker's concealment breaks; a player's attack on another turns every enemy hostile when
    /// the target was pacified, frees a quest foe from its restraint and makes the target hostile.
    /// </summary>
    private void ReactToAttack(long caster, long target)
    {
        DaggerfallConcealmentEffects.BreakNormal(State.Effects, caster);                          // Magic
        if (caster != DaggerfallActorIdentity.PlayerEntityId || target == caster) return;
        bool targetDefeated = State.Actors.TryGet(target, out ActorState? hitActor) && hitActor.IsDefeated;
        DaggerfallFriendlyFireResult friendlyFire = PartyHire.ObserveFriendlyFire(target, targetDefeated); // Dialogue: friendly-fire grace & morale
        if (friendlyFire.Handled)
        {
            if (!string.IsNullOrWhiteSpace(friendlyFire.Message))
                Presentation.SetOutcome(friendlyFire.Message);                                    // UiProjection
            if (!friendlyFire.TurnedHostile)
                return;
        }
        if (_enemyBehavior.IsPacified(target)) _enemyBehavior.MakeActiveEnemiesHostile();         // Actors
        State.Quests.ReleaseFoeRestraint(target);                                                 // Quests
        _enemyBehavior.MakeHostile(target);                                                       // Actors
        Introductions.ObserveActorHostile(target);                                                // Society: void vouches from attacked/hostile voucher
    }

    /// <summary>
    /// The impacts' list: the player's swings and the enemy strikes whose impact came due apply at the update's generation.
    /// </summary>
    private void ApplyAttackImpacts()
    {
        AttackImpactNotice[] impacts = [.. PlayerAttack.TakeImpacts(), .. _activities.TakeDueImpacts()];   // Combat
        if (impacts.Length == 0) return;
        if (_latestUpdateGeneration is not ulong generation) return;
        State.Kit.AttackExecution.ApplyImpacts(impacts, generation, _facts);                      // Combat
        DeliverFacts();                                                                           // Session
    }

    /// <summary>
    /// A relocation's list: retained input and open interaction state clear before the landing pose is installed. The
    /// Kit starts the next Engine proposal with detached motion, so stale floor support, jump state, and velocity
    /// cannot carry across a teleport or admitted content replacement. The body keeps its stance, or takes the one a
    /// remembered pose (a recall anchor, a door's or the ship's return) was taken in.
    /// </summary>
    private void ApplyRelocation(WorldPoint position, float yawRadians, float pitchRadians, CharacterStance? stance = null)
    {
        if (!float.IsFinite(yawRadians)) throw new ArgumentOutOfRangeException(nameof(yawRadians));
        if (!float.IsFinite(pitchRadians)) throw new ArgumentOutOfRangeException(nameof(pitchRadians));
        _input.Neutralize();                                                                      // Character
        _locomotion.Neutralize();                                                                 // Character
        NeutralizeGuard();                                                                        // Combat
        _appearance.ResetFootsteps();                                                             // Scene
        _climbing.Detach();                                                                       // Character
        _lootUi.CloseAll();                                                                       // UiProjection
        State.PlayerControl.YawRadians = yawRadians;                                              // Character
        State.PlayerControl.PitchRadians = pitchRadians;                                          // Character
        State.Transport.Ride.Reset();                                                             // Travel
        _spatial.Relocate(State.PlayerControl, position, stance);                                 // Character
        _camera.Update(State.PlayerControl);                                                      // Character
    }

    /// <summary>
    /// The mode's list: applies the mode the product decided. A mode change is a focus change, so held movement is
    /// dropped: a key held when play paused, a modal opened or the player died must not keep moving the character,
    /// and a release this interpreter never sees would leave it held forever.
    /// </summary>
    public void ApplyProductMode(ProductMode mode)
    {
        if (mode == _mode) return;
        _mode = mode;                                                                             // Session
        // Travel is offered in play and modal interaction; the entry screen and death leave it. A host
        // pause keeps the map, since resuming returns to the same workflow.
        if (mode is ProductMode.Title or ProductMode.Dead) Expedition.Close();                    // Travel
        _input.Neutralize();                                                                      // Character
        _locomotion.Neutralize();                                                                 // Character
        NeutralizeGuard();                                                                        // Combat
        _appearance.ResetFootsteps();                                                             // Scene
        ApplyDeathMode(mode);                                                                     // Session: death's list, above
        _modeLine.Say(mode, _condition.ModeLine(mode) ?? _interactions.ModeMessage(_mode));      // UiProjection, an exhaustion death's line Condition's
        _condition.EnterMode(mode);                                                               // Condition
        // A mode other than play holds the world from the change itself: a host pause forwards no later update that
        // could ask for the hold, and the Engine must stop admitting steps for the world it no longer runs. A pause
        // holds a playing cinematic too, since nothing is forwarded to show it.
        if (mode != ProductMode.Playing)
            _playerTime.Update(ActionDrivenPlay);                                                 // Time
        PublishPresentation();                                                                    // UiProjection
    }

    /// <summary>The activation's list for a site the exterior has just admitted.</summary>
    void IDaggerfallExteriorHost.RebuildActivation()
    {
        ReconcileNpcProjection(immediate: true);                                                  // Actors
        ReconcilePropertyContainers();                                                            // Session: the property containers' list
        ComposeActivation(_engine, _tuning.LootInteraction);                                      // Session: composition
        SyncWeatherContext();                                                                     // Exterior
    }

    /// <summary>What moves with the world's origin: the transient positions each owner keeps.</summary>
    void IDaggerfallExteriorHost.RebaseTransientWorld(Vector3 delta)
    {
        LooseItems.LetGo();                                                                       // Items: their piles moved with the origin
        _enemySplats?.LetGoFalls();                                                               // Developer: falling dead are laid as they are
        _engine.Presentation.ShiftParticles(delta);                                               // Scene: sparks and wisps in the air
        _combat.RebaseRangedFlight(delta);                                                        // Combat
        Casting.Rebase(delta);                                                                    // Magic
        _encounters.RebasePending(_activeProfileKey.LogicalId, delta);                            // Actors
        Population.RebaseTransient(delta);                                                        // Actors
        WildNavigation.MoveOrigin(delta);                                                         // Exterior: the wild grid
        Steps.MoveOrigin(delta);                                                                  // Actors: the ways found on it
        _climbing.MoveOrigin(delta);                                                              // Character: cached climb rail
        _enemyBehavior.Rebase(delta);                                                             // Actors: what enemies remember of places
        _dialogue?.Rebase(delta);                                                                 // Dialogue
        // Projected quest people keep their placement in the Engine Transform, which the origin
        // commit's EntityOriginRebaser already moved.
        // Ship return pose is detached in the land profile; active-world origin moves do not own it.
    }

    /// <summary>What entering a site resets and tells its owners.</summary>
    void IDaggerfallSiteTransitionHost.EnteredSite()
    {
        Steps.ForgetPlaces();                                                                     // Actors: the ways found on the last site's grids
        Casting.ClearTransient();                                                                 // Magic
        _enemyMagic.Clear();                                                                      // Actors
        _enemyBehavior.ClearEnemyMagic();                                                         // Actors
        _people.TrimUnused();                                                                     // Developer: release undrawn bodies after the new site settles (#12634)
        _enemySplats.TrimUnused();                                                                // Developer: release undrawn enemy/NPC bodies after the new site settles (#12634)
        Music.ChangeSite();                                                                       // Scene
        if (_site.ActiveSite is { } offerSite) State.Quests.EnterOfferSite(offerSite.Id, _activeProfileKey.Kind == DaggerfallWorldProfileKind.Dungeon);   // Quests
        Law.ReconcileSite();                                                                      // Society
    }

    /// <summary>
    /// What the departing projection takes with it. The player's swing ends with it and is retired inside the generation
    /// that admitted it (not the destination's); the caller's normal fact boundary publishes any consequence.
    /// </summary>
    void IDaggerfallSiteTransitionHost.RetireDepartingProjection(DaggerfallSiteProjection source)
    {
        if (_hanging?.Site == source.Appearance) { _hanging.Dispose(); _hanging = null; }       // Scene
        LooseItems.LetGo();                                                                       // Items
        _enemySplats?.LetGoFalls();                                                               // Developer
        source.DeactivateWaterTriggers(_latestSimulationStep ?? 0UL);                             // Exterior
        if (_latestUpdateGeneration is ulong swinging) PlayerAttack.Retire(swinging, "site changed"); // Combat
        _combat.ClearRangedFlight();                                                              // Combat
        Entrance.Release();                                                                       // Interiors
        DungeonText.CancelOnUnload();                                                             // Text
        // The destination is committed; restored item lifetimes settle before any presentation.
        ExpireConjuredItems();                                                                    // Session: the conjured items' list, below
    }

    /// <summary>
    /// The active dungeon's or interior's hanging roots, chains, cage and lanterns swing aside as the player and the enemies
    /// walk through them. Outdoors none hang: the exterior's origin moves under them.
    /// </summary>
    private void StepHanging(ProductUpdateFacts facts)
    {
        if (_sites.ActiveProfile.Kind == DaggerfallWorldProfileKind.Exterior)
        {
            _hanging?.Dispose();
            _hanging = null;
            return;
        }
        if (_hanging is not { Stale: false } || _hanging.Site != _appearance)
        {
            _hanging?.Dispose();
            _hanging = new DaggerfallHanging(_engine.Dynamics, _engine.Animation, _spatial, _appearance, _sites.Projection.Lighting,
                _sites.Projection.Inputs.Lights, _tuning.Hanging,
                message => _engine.Diagnostics.Publish(new DiagnosticsPublishRequest(DiagnosticsSeverity.Warning, DiagnosticsDisposition.Accepted,
                    "daggerfall.hanging", "hanging.unfit", message, string.Empty)));                          // Scene
        }
        if (!_hanging.Hangs) return;
        List<DaggerfallHangingActor> actors = [];
        if (State.PlayerControl.Position is { } feet)
            actors.Add(new(State.Actors.Player.DurableId, feet.ToVector(), _spatial.CurrentController.Shape.Radius,
                _spatial.CurrentController.Shape.StandingHeight));                                        // Actors: the player's controller
        foreach (ActorState actor in State.Actors.All)
            if (!actor.IsDefeated && actor.DurableId != State.Actors.Player.DurableId)
                actors.Add(new(actor.DurableId, actor.Position.ToVector(), DaggerfallContactBody.Envelope.HalfWidth,
                    DaggerfallContactBody.Envelope.Height));                                              // Combat: every actor's body
        _hanging.Step((float)(facts.FixedDeltaSeconds * facts.AdmittedStepCount), [.. actors], DrawnArt is not null);   // Scene
    }

    /// <summary>
    /// A detached actor's retirement: a dynamic actor an inactive site's delta keeps is found there, retired with
    /// everything it owns, let go from the deltas and forgotten by the quests that named it. False when no delta keeps it.
    /// </summary>
    private bool RetireDetachedActor(long npcId, string? requiredDefinition = null)
    {
        if (_sites.RetainedActor(npcId) is not { } retained) return false;                       // Interiors
        _roster.RetireDetached(retained.Actor, retained.Delta.ActorInventories, retained.Delta.Corpses,
            requiredDefinition, Casting.CancelItemReferences);                                    // Actors, with Items' and Magic's parts
        _sites.ReplaceDelta(retained.Profile, retained.Delta.WithoutActor(npcId));                // Interiors: the delta that kept it
        _roster.ReleaseDetachedOwners(npcId);                                                     // Actors, Items' owners
        _sites.ForgetRetainedActorEffects(retained.Profile, npcId);                               // Interiors: the other deltas
        State.Quests.ObserveFoeRemoval(npcId);                                                    // Quests
        return true;
    }

    /// <summary>
    /// The new game's list: the committed character's kit and spells are made before the title session is replaced, so
    /// a refusal leaves the title as it was; the new session (built at the bundle's start site) then stands the
    /// character where it begins, commits its choices, swaps the player definition's loadout for the kit, applies the
    /// background's standing, teaches the spells, fills the tracks, draws an armed start's weapon, expects the start's foes
    /// and starts the new-game quests. When an opening quest selects a variant of the start place as it starts, the game
    /// is begun again with that selection, so the place is built with it. A load restores its own inventory instead.
    /// </summary>
    public IGameSession CreateNewGame()
    {
        DaggerfallCharacterCreationChoices choices = _creation.NewGameChoices(_newGameInitialized);             // Character
        DaggerfallStartingKit kit = DaggerfallStartingKit.Make(_definitions, _random, choices, State.Character.Career);   // Items
        string[] spells = _creation.NewGameSpells(State.Character.Career, choices.CustomCareer is not null);   // Character
        DaggerfallSession game = Begin(null);
        if (!State.Quests.StateWorldUpdates(_composition.NewGameQuests)) return game;
        // An opening quest that updates the world updates it as it starts, which only running it can tell: its startup
        // runs now as the first update would run it, and a variant it selects for the place the game begins in is built
        // into a new game begun again with that selection, as a load builds with its saved one.
        DaggerfallWorldVariantSave[] selected;
        try
        {
            game.State.Quests.Advance(game.State.Variables, game._time.Calendar);                            // Quests
            selected = game._sites.RequireProfiles().CaptureVariants();                                        // Content
        }
        catch { game.Dispose(); throw; }
        DaggerfallSiteId? start = game._sites.Projection.Inputs.Site;
        if (!selected.Any(variant => start == new DaggerfallSiteId(variant.Region, variant.Location))) return game;
        game.Dispose();
        return Begin(selected);

        DaggerfallSession Begin(DaggerfallWorldVariantSave[]? variants)
        {
            var replacement = StartNew(_engine, _composition, variants);                                       // Session
            try
            {
                // An authored start pose is where the factory stood the player; without one the start profile receives a new
                // character as the donor does (a dungeon's Enter marker).
                if (_composition.StartPose is null) replacement._sites.PlaceNewCharacter();                    // Interiors
                replacement._creation.CommitNewCharacter(choices);                                             // Character
                DaggerfallStartingKit.ClearLoadout(replacement.State.Inventory, replacement.State.Equipment,
                    replacement.State.ItemInstances, replacement.State.Actors.Entities);                       // Items
                kit.Grant(replacement.State.Inventory, replacement.State.ItemInstances, replacement._uniqueItems,
                    replacement.State.Actors.Entities, replacement.EquipmentMoves, replacement.State.Currency.ReceiveGold);   // Items, its gold Economy's
                replacement.State.Social.ApplyBackground(replacement._definitions, replacement.State.Character.Career,
                    choices.Background!);                                                                      // Society
                replacement._creation.CompleteNewCharacter(spells, replacement.State.Actors.Player.Stats);     // Character
                if (_definitions.NewGame.Armed) replacement.State.WeaponDrawn = true;                          // Character: the wielded kit weapon drawn
                replacement._nearbySpawn.Expect(_definitions.NewGame.Foes);                                    // Actors
                replacement._newGameInitialized = true;                                                        // Session
                replacement.State.Quests.StartNewGame(_composition.NewGameQuests);                             // Quests
                replacement.Presentation.SetOutcome($"New game initialized for {choices.Name}.");              // UiProjection
                return replacement;
            }
            catch { replacement.Dispose(); throw; }
        }
    }

    /// <summary>
    /// The acts' list: the player's own requests from one simulation step, a shortcut first taking the slice, the
    /// weapon readied or sheathed, the swing pressed, the use, then the panel buttons.
    /// </summary>
    private void ApplyPlayerActs(DaggerfallPlayerActs acts)
    {
        foreach (string shortcut in acts.Shortcuts) _dispatch.ApplyShortcut(shortcut);           // UiProjection
        acts = acts.AfterShortcuts(InputRefusals);                                                // Character
        if (acts.ToggleWeapon) ToggleWeapon();                                                    // Character, Travel's hands
        _appearance.UpdateRightHandEquipment(State.Equipment.Read(), State.WeaponDrawn);         // Scene
        LookReceipt currentLook = _input.ResolveCurrentLook(State.PlayerControl);                 // Character
        if (acts.Attack && LooseItems.Throw(Hand(currentLook))) acts = acts with { Attack = false };   // Items: attack throws what is carried
        if (acts.Swings(State.Effects.ControlsFor(DaggerfallActorIdentity.PlayerEntityId), State.WeaponDrawn, InputRefusals))   // Character
        {
            if (acts.Attack) PlayerAttack.Clock.Press();                                          // Combat
            if (acts.Kick) PlayerAttack.Clock.PressKick();                                        // Combat
        }
        if (acts.Interact)
            _ = TryActivateContextual(currentLook);                                               // Session: the use's list, above
        // A panel button asks the DOM for a panel during ordinary play, which is where the keyboard's
        // own I, C and Escape are heard. While a modal or a death holds the world the DOM already has
        // a panel in front of the player, so a request there would fight the mode rather than serve it.
        // Two panel buttons in one admitted slice ask in a fixed order and the last one stands, which
        // is what the DOM's own key handling does with two keys in one frame: one panel can open, so
        // the earlier press must not swallow the later one.
        if (acts.Inventory) RequestPanel(DaggerfallPanel.Inventory);                             // UiProjection
        if (acts.Character) RequestPanel(DaggerfallPanel.Character);                             // UiProjection
        if (acts.Map) RequestPanel(DaggerfallPanel.Map);                                         // UiProjection
        if (acts.Menu) RequestPanel(DaggerfallPanel.Menu);                                       // UiProjection
    }

    /// <summary>
    /// The deferred acts' list: the acts a step held behind an enemy hit on the player run once this update's impacts
    /// have landed, unless a lethal impact or a legal modal now holds the world, and their facts are delivered.
    /// </summary>
    private void ApplyDeferredPlayerActs()
    {
        if (_actTiming.TakeDeferred(Law.ModalOpen, State.Actors.Player.IsDefeated
            || State.Actors.Player.Stats.GetTrack(TrackId.Parse(DaggerfallMechanicsIds.Health.Value)).Current <= 0d) is not { } acts)
            return;                                                                               // Character, Society's modal
        ApplyPlayerActs(acts);                                                                    // Session: the acts' list, above
        DeliverFacts();                                                                           // Session
    }

    /// <summary>
    /// The triggers' list: the step's one trigger request carries the water, the active dungeon actions' triggers and
    /// the player (Character builds and sends it and swimming reads its facts), then the dungeon actions hear it.
    /// </summary>
    private void ReconcileTriggers(CharacterStepEnvironment environment, ulong simulationStep, DaggerfallDungeonActionGraph? actionGraph)
    {
        SpatialTriggerReconcileResult reconciliation = _movement.ReconcileTriggers(environment, simulationStep,
            actionGraph is null ? [] : _sites.Interiors.ActionTriggers.ContactColliders(actionGraph, simulationStep));   // Character, Interiors' triggers
        if (actionGraph is not null)
            _ = DungeonActions.Report(_sites.Interiors.ActionTriggers.Dispatch(actionGraph, reconciliation.Facts.Span,
                State.Actors.Player.Actor.Entity));                                               // Interiors
    }

    /// <summary>Evaluates active blood-feud kin confrontations and hired hunter dispatches in the active settlement.</summary>
    private void StepFeudVendetta(double deltaSeconds)
    {
        float dt = (float)Math.Max(0d, deltaSeconds);
        SpeechBubbles.Step(dt, State.Actors);
        HostilityAudioBarks?.Step(dt, State.Actors);

        if (_site.ActiveSite is null)
            return;
        if (_sites.Projection.Inputs.ProfileKind == DaggerfallWorldProfileKind.Exterior && !_exterior.ActiveLocationLoaded)
            return;

        DaggerfallWorldProfileKey currentProfile = _activeProfileKey;
        bool profileChanged = SyncVendettaSceneProfile(currentProfile);
        if (!profileChanged)
        {
            _vendettaCheckAccumulator += deltaSeconds;
            if (_vendettaCheckAccumulator < 1.0d)
                return;
            _vendettaCheckAccumulator = 0d;
        }

        int day = checked((int)_time.Calendar.DayNumber);
        _ = FeudVendetta.EvaluateSceneKinConfrontations(_site.ActiveSite, State.PlayerControl.Position, day);
        _ = FeudVendetta.EvaluateSiteHunterDispatch(_site.ActiveSite, _sites.Projection.Inputs.ProfileKind, State.PlayerControl.Position, day);
    }

    /// <summary>A melee strike a test or tool asks for outside a step: the timeline, the strike, its facts and the publication.</summary>
    internal void ResolveExplicitMelee(ExplicitMeleeRequest request)
    {
        _latestUpdateGeneration = request.Generation;                                             // Session
        _latestSimulationStep = request.SimulationStep;                                           // Session
        State.Kit.AttackExecution.ObserveTimeline(request.Generation, request.SimulationStep);    // Combat
        _combat.ResolveExplicit(request, _facts);                                                 // Combat
        DeliverFacts();                                                                           // Session
        PublishPresentation();                                                                    // UiProjection
    }
}
