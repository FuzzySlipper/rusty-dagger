using System.Globalization;
using RustyWorlds.Questing;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>One persisted journal line written by a Rusty Worlds <see cref="Quest"/>.</summary>
internal sealed record DaggerfallWorldsQuestLogSave(string QuestName, string Text);

/// <summary>Persisted state of Daggerfall's Rusty Worlds <see cref="Quests"/> runner (DEC-14).</summary>
internal sealed record DaggerfallWorldsQuestsSave(
    QuestsState State,
    string[] Facts,
    string[] Reported,
    DaggerfallWorldsQuestLogSave[] Logs)
{
    internal static DaggerfallWorldsQuestsSave Empty { get; } = new(new QuestsState(0, []), [], [], []);

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(State);
        ArgumentNullException.ThrowIfNull(Facts);
        ArgumentNullException.ThrowIfNull(Reported);
        ArgumentNullException.ThrowIfNull(Logs);
    }
}

/// <summary>Hooks Daggerfall's curated Worlds <see cref="QuestKind"/>s invoke when steps complete.</summary>
internal sealed record DaggerfallWorldsQuestHooks(
    Action<string, bool> WriteGlobal,
    Func<string, bool> ReadGlobal,
    Action<ulong>? GrantGold = null,
    Action<string>? PlayVideo = null,
    Func<bool>? CureLycanthropy = null,
    Func<bool>? CureVampirism = null,
    Action<string>? ObservePoliticalQuest = null);

/// <summary>
/// Daggerfall's curated quest runner on Rusty Worlds <see cref="Quests"/> (DEC-14).
/// Hosts Daggerfall's 8-chapter main story arc plus 12 iconic guild, affliction, Daedric, and political
/// quests as clean, statically-validated <see cref="QuestKind"/>s, replacing the general 180-script
/// classic <c>.QBN</c> corpus requirement.
/// </summary>
internal sealed class DaggerfallWorldsQuests
{
    /// <summary>Canonical event names passed to <see cref="Quests.Tell"/> and validated by <see cref="QuestKind.Check"/>.</summary>
    internal static readonly IReadOnlyList<string> ToldEvents =
    [
        "talked",
        "killed",
        "arrived",
        "item",
        "delivered",
        "global",
    ];

    /// <summary>Human-readable journal titles for every curated Daggerfall <see cref="QuestKind"/>.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["main.brisienna-letter"] = "Lady Brisienna's Summons",
        ["main.morgiah-wedding"] = "Morgiah's Wedding",
        ["main.mynisera-letters"] = "Queen Mynisera's Letters",
        ["main.king-of-worms"] = "The Necromancer's Bargain",
        ["main.lysandus-revenge"] = "Lysandus's Revenge",
        ["main.totem-of-tiber-septim"] = "The Totem of Tiber Septim",
        ["main.mantellan-crux"] = "Journey to Aetherius",
        ["main.warp-in-the-west"] = "The Warp in the West",
        ["guild.fighters.giant-hunt"] = "Fighters Guild: Clear the Giant's Lair",
        ["guild.fighters.guard-vigil"] = "Fighters Guild: Night Watch",
        ["guild.mages.rogue-mage"] = "Mages Guild: The Rogue Battlemage",
        ["guild.mages.ingredient-delivery"] = "Mages Guild: Rare Reagents",
        ["guild.thieves.heist"] = "Thieves Guild: Stolen Ledger",
        ["guild.dark-brotherhood.contract"] = "Dark Brotherhood: A Quiet Contract",
        ["guild.temple.pilgrimage"] = "Temple: Shrine Blessing",
        ["guild.knightly.dragon-hunt"] = "Knightly Order: Slay the Wyrm",
        ["affliction.cure-lycanthropy"] = "Cure for Lycanthropy",
        ["affliction.cure-vampirism"] = "Cure for Vampirism",
        ["daedric.prince-boon"] = "Daedric Prince's Favor",
        ["politics.iliac-play"] = "Iliac Bay Political Commission",
    };

    private static readonly (string Recipient, string Key, ulong Gold, string Video)[] TotemRecipients =
    [
        ("Gothryd", "gothryd", 0UL, "ANIM0014.VID"),
        ("Akorithi", "akorithi", 100_000UL, "ANIM0009.VID"),
        ("Brisienna", "brisienna", 0UL, "ANIM0010.VID"),
        ("KingOfWorms", "king-of-worms", 0UL, "ANIM0006.VID"),
        ("Gortwog", "gortwog", 0UL, "ANIM0008.VID"),
        ("Underking", "underking", 0UL, "ANIM0015.VID"),
        ("Eadwyre", "eadwyre", 0UL, "ANIM0007.VID"),
    ];

    private const double MinutesPerDay = DaggerfallCalendar.HoursPerDay * DaggerfallCalendar.MinutesPerHour;

    private readonly DaggerfallWorldsQuestHooks _hooks;
    private readonly HashSet<string> _facts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    private readonly List<DaggerfallWorldsQuestLogSave> _logs = [];
    private readonly List<string> _warnings = [];
    private readonly IReadOnlyList<QuestKind> _kinds;
    private readonly Quests _quests;

    internal DaggerfallWorldsQuests(DaggerfallWorldsQuestHooks hooks)
    {
        _hooks = hooks ?? throw new ArgumentNullException(nameof(hooks));
        _kinds = BuildCatalog();
        _quests = new Quests(_kinds, warning => _warnings.Add(warning), new DaggerfallQuestRules(this));
    }

    /// <summary>Underlying Rusty Worlds <see cref="Quests"/> engine.</summary>
    internal Quests Engine => _quests;

    /// <summary>Every curated Daggerfall <see cref="QuestKind"/> registered in this engine.</summary>
    internal IReadOnlyList<QuestKind> Kinds => _kinds;

    /// <summary>Any warnings reported by the Worlds quest engine during stepping or restore.</summary>
    internal IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Starts a curated quest of <paramref name="kind"/> at <paramref name="nowMinutes"/>.</summary>
    internal Quest Take(string kind, double nowMinutes)
    {
        Quest started = _quests.Take(kind, nowMinutes);
        if (OpeningLog(kind) is { } opening)
            Log(started.Name, opening);
        Advance(nowMinutes);
        return started;
    }

    /// <summary>Starts a curated quest if its parts are free; returns null otherwise.</summary>
    internal Quest? TryTake(string kind, double nowMinutes, out string? lacks)
    {
        Quest? started = _quests.TryTake(kind, nowMinutes, out lacks);
        if (started is not null)
        {
            if (OpeningLog(kind) is { } opening)
                Log(started.Name, opening);
            Advance(nowMinutes);
        }
        return started;
    }

    /// <summary>Records a player answer (<see cref="QuestAnswer"/>) to an offered quest and steps the engine.</summary>
    internal string? Answer(Quest quest, QuestAnswer answer, double nowMinutes)
    {
        string? refusal = _quests.Answers(quest, answer, nowMinutes);
        if (refusal is null) Advance(nowMinutes);
        return refusal;
    }

    /// <summary>Tells the quest engine that a world event happened (e.g. talked, killed, arrived, item, delivered, global).</summary>
    internal void Tell(string what, string? thing, double nowMinutes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        string key = FactKey(what, thing);
        _facts.Add(key);
        if (what == "talked" && !string.IsNullOrWhiteSpace(thing))
            _reported.Add(thing);
        _quests.Tell(what, thing);
        Advance(nowMinutes);
    }

    /// <summary>Settles any due <see cref="Limit"/>s up to <paramref name="nowMinutes"/> and evaluates ready <see cref="Wait"/>s.</summary>
    internal void Advance(double nowMinutes)
    {
        int guard = 0;
        while (guard++ < 256)
        {
            bool progressed = false;
            while (_quests.NextAt is double due && due <= nowMinutes)
            {
                _quests.SettleAt(due);
                progressed = true;
            }
            while (_quests.Look(nowMinutes))
                progressed = true;
            if (!progressed) break;
        }
    }

    /// <summary>Appends active and finished Rusty Worlds quests into Daggerfall's journal presentation.</summary>
    internal DaggerfallQuestJournalPresentation AppendJournal(DaggerfallQuestJournalPresentation existing, DaggerfallCalendar now)
    {
        if (_quests.All.Count == 0) return existing;
        long nowMinutes = checked(now.DayNumber * DaggerfallCalendar.HoursPerDay * DaggerfallCalendar.MinutesPerHour
            + now.Hour * DaggerfallCalendar.MinutesPerHour + now.Minute);

        List<DaggerfallQuestJournalGroup> active = [.. existing.Active];
        List<DaggerfallFinishedQuestJournalGroup> finished = [.. existing.Finished];

        foreach (Quest quest in _quests.All)
        {
            string title = Titles.GetValueOrDefault(quest.Kind.Name, quest.Kind.Name);
            DaggerfallQuestRenderedMessage[] entries =
            [
                .. _logs.Where(log => log.QuestName == quest.Name)
                    .Select((log, idx) => new DaggerfallQuestRenderedMessage(quest.Name, idx + 1, DaggerfallQuestMessageDelivery.Journal, log.Text, [])),
            ];
            if (quest.IsOpen)
            {
                string? deadline = null;
                double? earliest = quest.Limits.Select(quest.Until).Where(u => u.HasValue).Select(u => u!.Value).Order().FirstOrDefault();
                if (earliest is double due && due > 0)
                {
                    long remainingMinutes = Math.Max(0, (long)Math.Ceiling(due - nowMinutes));
                    DaggerfallCalendar dueDate = DaggerfallCalendar.FromAbsoluteSeconds(checked(now.ToAbsoluteSeconds() + remainingMinutes * DaggerfallCalendar.SecondsPerMinute));
                    deadline = $"Due by {dueDate.DescribeDate()} at {dueDate.DescribeTime()} ({DaggerfallCalendar.DescribeDuration(remainingMinutes * DaggerfallCalendar.SecondsPerMinute)} left)";
                }
                active.Add(new DaggerfallQuestJournalGroup(quest.Name, title, deadline, entries));
            }
            else
            {
                bool succeeded = string.Equals(quest.End, "completed", StringComparison.Ordinal);
                long endedMinutes = (long)Math.Max(0, Math.Round(quest.EndedAt ?? nowMinutes));
                string day = DaggerfallCalendar.FromAbsoluteSeconds(checked(endedMinutes * DaggerfallCalendar.SecondsPerMinute)).DescribeDate();
                string status = succeeded ? $"Completed on {day}" : $"Ended ({quest.End ?? "stopped"}) on {day}";
                finished.Add(new DaggerfallFinishedQuestJournalGroup(quest.Name, title, succeeded, status, entries));
            }
        }

        return new DaggerfallQuestJournalPresentation(active, finished);
    }

    internal DaggerfallWorldsQuestsSave Capture() =>
        new(_quests.Read(), [.. _facts.Order(StringComparer.Ordinal)], [.. _reported.Order(StringComparer.Ordinal)], [.. _logs]);

    internal void Restore(DaggerfallWorldsQuestsSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        saved.Validate();
        _facts.Clear();
        _facts.UnionWith(saved.Facts);
        _reported.Clear();
        _reported.UnionWith(saved.Reported);
        _logs.Clear();
        _logs.AddRange(saved.Logs);
        _warnings.Clear();
        _quests.Restore(saved.State);
    }

    private bool HasFact(string what, string? thing = null) => _facts.Contains(FactKey(what, thing));

    private static string FactKey(string what, string? thing) =>
        string.IsNullOrWhiteSpace(thing) ? what : $"{what}:{thing}";

    private void Log(string questName, string text)
    {
        if (!_logs.Any(l => l.QuestName == questName && l.Text == text))
            _logs.Add(new DaggerfallWorldsQuestLogSave(questName, text));
    }

    private static string? OpeningLog(string kind) => kind switch
    {
        "main.brisienna-letter" => "Lady Brisienna Magnessen has summoned me to meet her at an inn in the province of Daggerfall within thirty days.",
        "main.morgiah-wedding" => "Princess Morgiah of Wayrest asked me to deliver a sealed letter to the King of Worms in Scourg Barrow.",
        "main.mynisera-letters" => "Queen Mynisera seeks the Emperor's missing letter, last traced to the court of Wayrest and Sentinel.",
        "main.king-of-worms" => "Mannimarco, King of Worms, demands the Soul of the Scarab in exchange for his counsel on Lysandus.",
        "main.lysandus-revenge" => "The restless shade of King Lysandus demands vengeance upon his murderer, Lord Woodborne.",
        "main.totem-of-tiber-septim" => "With Lysandus avenged, I must recover the Totem of Tiber Septim and choose who in the Iliac Bay shall wield it.",
        "main.mantellan-crux" => "The path to Aetherius stands open. I must traverse the Mantellan Crux and claim the Mantella.",
        "main.warp-in-the-west" => "The Mantella is freed. The powers of the Iliac Bay now face the consequences of my choice.",
        "guild.fighters.giant-hunt" => "The Fighters Guild has contracted me to track down and slay a rampaging giant.",
        "guild.fighters.guard-vigil" => "The Fighters Guild has posted me to keep watch through the night.",
        "guild.mages.rogue-mage" => "The Mages Guild requires the defeat of a rogue battlemage menacing the province.",
        "guild.mages.ingredient-delivery" => "The Mages Guild needs rare alchemical reagents delivered before they spoil.",
        "guild.thieves.heist" => "The Thieves Guild wants a merchant's hidden ledger lifted and brought back quietly.",
        "guild.dark-brotherhood.contract" => "The Dark Brotherhood has marked a target for quiet elimination.",
        "guild.temple.pilgrimage" => "The Temple has sent me on a pilgrimage to receive a shrine's blessing.",
        "guild.knightly.dragon-hunt" => "The Knightly Order has charged me to slay a wyrm threatening the realm.",
        "affliction.cure-lycanthropy" => "I have learned of a ritual to purge the beast blood of lycanthropy.",
        "affliction.cure-vampirism" => "A hunter's trail leads to the bloodline elder whose death can break my vampiric curse.",
        "daedric.prince-boon" => "A Daedric Prince has demanded the defeat of a rival champion in return for a dark artifact.",
        "politics.iliac-play" => "A seat of the Iliac Bay has commissioned a quiet political play against its rivals.",
        _ => null,
    };

    private IReadOnlyList<QuestKind> BuildCatalog()
    {
        List<QuestKind> catalog =
        [
            // --- Main Story Arc (8 chapters) ---
            new QuestKind("main.brisienna-letter", ["completed", "expired"],
            [
                new Wait("began", _ => true) { Starts = ["too-late"], Opens = ["met-brisienna"], Needs = "Letter delivered" },
                new Wait("met-brisienna", _ => HasFact("talked", "brisienna"), q =>
                {
                    _hooks.WriteGlobal("BrisiennaMet", true);
                    Log(q.Name, "I met Lady Brisienna and learned the Emperor's true concerns in the Iliac Bay.");
                }) { AtFirst = false, On = ["talked"], Ends = "completed", Needs = "Meet Lady Brisienna in Daggerfall" },
            ])
            {
                Parts = [new QuestPart("brisienna", _ => ["brisienna"], null) { Shared = true }],
                Limits = [new Limit("too-late", q => q.Began + 30 * MinutesPerDay, "Lady Brisienna will leave Daggerfall after thirty days.") { Ends = "expired" }],
            },

            new QuestKind("main.morgiah-wedding", ["completed"],
            [
                new Wait("delivered-letter", _ => HasFact("talked", "king-of-worms"), q =>
                {
                    _hooks.WriteGlobal("MorgiahSatisfied", true);
                    Log(q.Name, "I delivered Morgiah's letter to the King of Worms in Scourg Barrow.");
                }) { On = ["talked"], Ends = "completed", Needs = "Deliver Morgiah's letter to the King of Worms" },
            ])
            {
                Parts = [new QuestPart("king-of-worms", _ => ["king-of-worms"], null) { Shared = true }],
            },

            new QuestKind("main.mynisera-letters", ["completed"],
            [
                new Wait("returned-letter", _ => HasFact("talked", "mynisera"), q =>
                {
                    _hooks.WriteGlobal("MyniseraSatisfied", true);
                    Log(q.Name, "Queen Mynisera accepted the Emperor's letter and revealed what she knows of Lysandus.");
                }) { On = ["talked"], Ends = "completed", Needs = "Return the Emperor's letter to Queen Mynisera" },
            ])
            {
                Parts = [new QuestPart("mynisera", _ => ["mynisera"], null) { Shared = true }],
            },

            new QuestKind("main.king-of-worms", ["completed"],
            [
                new Wait("delivered-scarab", _ => HasFact("delivered", "scarab"), q =>
                {
                    _hooks.WriteGlobal("KingOfWormsSatisfied", true);
                    Log(q.Name, "The King of Worms received the Scarab and revealed Lord Woodborne's treachery.");
                }) { On = ["delivered"], Ends = "completed", Needs = "Deliver the Scarab to the King of Worms" },
            ])
            {
                Parts = [new QuestPart("scarab", _ => ["scarab"], null) { Shared = true }],
            },

            new QuestKind("main.lysandus-revenge", ["completed"],
            [
                new Wait("slain-woodborne", _ => HasFact("killed", "woodborne"), q =>
                {
                    _hooks.WriteGlobal("LiftedCurse", true);
                    _hooks.PlayVideo?.Invoke("ANIM0013.VID");
                    Log(q.Name, "Lord Woodborne is dead. King Lysandus's ghost rests at last, and the curse on Daggerfall is lifted.");
                    if (!_quests.All.Any(existing => existing.Kind.Name == "main.totem-of-tiber-septim"))
                        Take("main.totem-of-tiber-septim", q.EndedAt ?? q.Began);
                }) { On = ["killed"], Ends = "completed", Needs = "Slay Lord Woodborne to lift Lysandus's curse" },
            ])
            {
                Parts = [new QuestPart("woodborne", _ => ["woodborne"], null) { Shared = true }],
            },

            new QuestKind("main.totem-of-tiber-septim", ["completed"],
            [
                .. TotemRecipients.Select(entry => new Wait($"give-totem-{entry.Key}", _ => HasFact("delivered", $"totem:{entry.Key}"), q =>
                {
                    _hooks.WriteGlobal(entry.Recipient + "GotTotem", true);
                    if (entry.Gold > 0) _hooks.GrantGold?.Invoke(entry.Gold);
                    Log(q.Name, $"I delivered the Totem of Tiber Septim to {entry.Recipient}.");
                    if (!_quests.All.Any(existing => existing.Kind.Name == "main.mantellan-crux"))
                        Take("main.mantellan-crux", q.EndedAt ?? q.Began);
                }) { On = ["delivered"], Ends = "completed", Needs = $"Deliver the Totem of Tiber Septim to {entry.Recipient}" }),
            ])
            {
                Parts = [new QuestPart("totem", _ => ["totem-of-tiber-septim"], null) { Shared = true }],
            },

            new QuestKind("main.mantellan-crux", ["completed"],
            [
                new Wait("freed-mantella", _ => HasFact("global", "FinishedMantellanCrux") || _hooks.ReadGlobal("FinishedMantellanCrux"), q =>
                {
                    _hooks.WriteGlobal("FinishedMantellanCrux", true);
                    Log(q.Name, "I survived the Mantellan Crux and freed the Mantella from Aetherius.");
                    if (!_quests.All.Any(existing => existing.Kind.Name == "main.warp-in-the-west"))
                        Take("main.warp-in-the-west", q.EndedAt ?? q.Began);
                }) { On = ["global"], Ends = "completed", Needs = "Free the Mantella in Aetherius" },
            ]),

            new QuestKind("main.warp-in-the-west", ["completed"],
            [
                new Wait("ending-delivered", _ => _hooks.ReadGlobal("FinishedMantellanCrux")
                    && TotemRecipients.Any(r => _hooks.ReadGlobal(r.Recipient + "GotTotem")), q =>
                {
                    var chosen = TotemRecipients.First(r => _hooks.ReadGlobal(r.Recipient + "GotTotem"));
                    _hooks.PlayVideo?.Invoke("ANIM0003.VID");
                    _hooks.PlayVideo?.Invoke(chosen.Video);
                    _hooks.WriteGlobal(chosen.Recipient + "Ending", true);
                    Log(q.Name, $"The Numidium awakened under {chosen.Recipient}'s banner, reshaping the Iliac Bay forever.");
                }) { On = ["global"], Ends = "completed", Needs = "Witness the Warp in the West" },
            ]),

            // --- Curated Iconic Guild, Affliction, Daedric & Political Quests (12 kinds) ---
            TwoStageGuildQuest("guild.fighters.giant-hunt", "fighters-patron", "giant", "killed", "The giant has fallen. I should report back to the Fighters Guild.", "The Fighters Guild rewarded me for slaying the giant.", 14),
            TwoStageGuildQuest("guild.fighters.guard-vigil", "fighters-patron", "watch-post", "arrived", "The night watch passed without incident. Time to report back.", "The Fighters Guild paid me for keeping watch.", 2),
            TwoStageGuildQuest("guild.mages.rogue-mage", "mages-patron", "rogue-mage", "killed", "The rogue battlemage is defeated. I should inform the Mages Guild.", "The Mages Guild commended me for stopping the rogue mage.", 14),
            SingleStageDeliveryQuest("guild.mages.ingredient-delivery", "mages-patron", "reagents", "The Mages Guild received the rare reagents in time.", 10),
            TwoStageGuildQuest("guild.thieves.heist", "thieves-patron", "merchant-ledger", "item", "I have the merchant's ledger. Time to return to the Thieves Guild.", "The Thieves Guild took the ledger and paid my cut.", 10),
            TwoStageGuildQuest("guild.dark-brotherhood.contract", "brotherhood-patron", "contract-mark", "killed", "The mark is silenced. I should report back to the Dark Brotherhood.", "The Dark Brotherhood acknowledged the completed contract.", 14),
            TwoStageGuildQuest("guild.temple.pilgrimage", "temple-patron", "holy-shrine", "arrived", "I received the blessing at the shrine. Time to return to the Temple.", "The Temple blessed me for completing the pilgrimage.", 14),
            TwoStageGuildQuest("guild.knightly.dragon-hunt", "knightly-patron", "wyrm", "killed", "The wyrm is slain. I should report my victory to the Knightly Order.", "The Knightly Order honored me for slaying the wyrm.", 21),

            new QuestKind("affliction.cure-lycanthropy", ["completed"],
            [
                new Wait("ritual-complete", _ => HasFact("talked", "lycanthropy-healer"), q =>
                {
                    _hooks.CureLycanthropy?.Invoke();
                    Log(q.Name, "The ritual succeeded; the curse of lycanthropy has been purged from my blood.");
                }) { On = ["talked"], Ends = "completed", Needs = "Complete the lycanthropy cure ritual" },
            ])
            {
                Parts = [new QuestPart("healer", _ => ["lycanthropy-healer"], null) { Shared = true }],
            },

            new QuestKind("affliction.cure-vampirism", ["completed"],
            [
                new Wait("cured", _ => HasFact("killed", "vampire-elder"), q =>
                {
                    _hooks.CureVampirism?.Invoke();
                    Log(q.Name, "With the bloodline elder destroyed, my vampiric curse is broken.");
                }) { On = ["killed"], Ends = "completed", Needs = "Slay the bloodline elder to cure vampirism" },
            ])
            {
                Parts = [new QuestPart("bloodline", _ => ["vampire-elder"], null) { Shared = true }],
            },

            TwoStageGuildQuest("daedric.prince-boon", "daedric-prince", "rival-champion", "killed", "The rival champion has fallen. The Daedric Prince awaits.", "The Daedric Prince granted me a dark boon.", 30),

            new QuestKind("politics.iliac-play", ["completed", "expired"],
            [
                new Wait("began", _ => true) { Starts = ["window-closed"], Opens = ["play-executed"], Needs = "Commission accepted" },
                new Wait("play-executed", _ => HasFact("talked", "political-target"), q =>
                {
                    _hooks.ObservePoliticalQuest?.Invoke(q.Name);
                    Log(q.Name, "The political commission is complete; the balance of the Iliac Bay shifts.");
                }) { AtFirst = false, On = ["talked"], Ends = "completed", Needs = "Carry out the political commission" },
            ])
            {
                Parts = [new QuestPart("patron", _ => ["political-patron"], null) { Shared = true }],
                Limits = [new Limit("window-closed", q => q.Began + 14 * MinutesPerDay, "The political opportunity passes after fourteen days.") { Ends = "expired" }],
            },
        ];

        return catalog;
    }

    private QuestKind TwoStageGuildQuest(string name, string patron, string target, string stageEvent,
        string midLog, string doneLog, int days) =>
        new(name, ["completed", "expired", "declined"],
        [
            new Wait("began", _ => true)
            {
                Starts = ["deadline"],
                Opens = ["offer-declined", "objective-done"],
                Offers = _ => patron,
                Needs = "Commission offered",
            },
            new Wait("offer-declined", q => q.Answer is QuestAnswer.No or QuestAnswer.GivenBack, q =>
            {
                Log(q.Name, "I declined or returned this commission.");
            }) { AtFirst = false, Ends = "declined", Needs = "Decline or return the commission" },
            new Wait("objective-done", _ => HasFact(stageEvent, target), q =>
            {
                Log(q.Name, midLog);
            }) { AtFirst = false, On = [stageEvent], Opens = ["reported"], Needs = $"Complete objective ({stageEvent}:{target})" },
            new Wait("reported", _ => HasFact("talked", patron), q =>
            {
                Log(q.Name, doneLog);
            }) { AtFirst = false, On = ["talked"], Ends = "completed", Needs = $"Report back to {patron}" },
        ])
        {
            Parts =
            [
                new QuestPart("patron", _ => [patron], null) { Shared = true },
                new QuestPart("target", _ => [target], null) { Shared = true },
            ],
            Limits = [new Limit("deadline", q => q.Began + days * MinutesPerDay, $"The patron expects results within {days} days.") { Ends = "expired" }],
        };

    private QuestKind SingleStageDeliveryQuest(string name, string patron, string item, string doneLog, int days) =>
        new(name, ["completed", "expired"],
        [
            new Wait("began", _ => true) { Starts = ["deadline"], Opens = ["delivered"], Needs = "Delivery accepted" },
            new Wait("delivered", _ => HasFact("delivered", item), q =>
            {
                Log(q.Name, doneLog);
            }) { AtFirst = false, On = ["delivered"], Ends = "completed", Needs = $"Deliver {item}" },
        ])
        {
            Parts = [new QuestPart("patron", _ => [patron], null) { Shared = true }],
            Limits = [new Limit("deadline", q => q.Began + days * MinutesPerDay, $"Must be delivered within {days} days.") { Ends = "expired" }],
        };

    private sealed class DaggerfallQuestRules(DaggerfallWorldsQuests owner) : IQuestRules
    {
        public bool Knows(string asker, Quest quest) => owner._reported.Contains(asker);
    }
}
