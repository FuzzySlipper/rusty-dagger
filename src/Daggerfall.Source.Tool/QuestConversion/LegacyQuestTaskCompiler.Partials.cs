using System.Globalization;
using System.Text.RegularExpressions;
using WorldRpg.Rulesets.Daggerfall;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace Daggerfall.Source.Tool.QuestConversion;

internal static partial class LegacyQuestTaskCompiler
{
    // From DaggerfallQuestActorClicks.cs
    private static readonly System.Text.RegularExpressions.Regex ClickedActor = Header(@"^clicked\s+(?<kind>npc|foe)\s+(?<symbol>[a-zA-Z0-9_.-]+)(?:\s+(?:say|saying)\s+(?<message>[a-zA-Z0-9_.]+)|\s+and\s+at\s+least\s+(?<gold>\d+)\s+gold\s+otherwise\s+do\s+(?<task>[a-zA-Z0-9_.]+))?$");
    private static readonly System.Text.RegularExpressions.Regex ClickedPaidNpc = Header(@"^clicked\s+(?<symbol>[a-zA-Z0-9_.-]+)\s+and\s+at\s+least\s+(?<gold>\d+)\s+gold\s+otherwise\s+do\s+(?<task>[a-zA-Z0-9_.]+)$");
    private static LegacyQuestTaskOperation? CompileActorClick(string line, int sourceLine)
    {
        var match = ClickedActor.Match(line);
        if (!match.Success) match = ClickedPaidNpc.Match(line);
        if (!match.Success) return null;
        string text = match.Groups["message"].Value;
        int? message = int.TryParse(text, out int parsed) ? parsed : null;
        return new(match.Groups["kind"].Value.Equals("foe", StringComparison.OrdinalIgnoreCase) ? LegacyQuestTaskOperationKind.ClickedFoe : LegacyQuestTaskOperationKind.ClickedNpc,
            sourceLine, line, match.Groups["task"].Success ? [Canonical(match.Groups["symbol"].Value), Canonical(match.Groups["task"].Value)] : [Canonical(match.Groups["symbol"].Value)], [], message,
            Step: match.Groups["gold"].Success ? Step(match.Groups["gold"].Value, sourceLine) : null, MessageAlias: message is null && text.Length > 0 ? text : null);
    }

    // From DaggerfallQuestDialogueLinks.cs
    private static readonly Regex DialogueLink = Header(@"^(?<verb>add\s+dialog|dialog\s+link)\s+for(?:\s+location\s+(?<location>[a-zA-Z0-9_.-]+))?(?:\s+person\s+(?<person>[a-zA-Z0-9_.-]+))?(?:\s+item\s+(?<item>[a-zA-Z0-9_.-]+))?$");
    private static LegacyQuestTaskOperation? CompileDialogueLink(string line, int sourceLine)
    {
        var match = DialogueLink.Match(line);
        if (!match.Success) return null;
        var targets = new List<string>();
        foreach (string kind in new[] { "location", "person", "item" })
            if (match.Groups[kind].Success) { targets.Add(kind); targets.Add(Canonical(match.Groups[kind].Value)); }
        return targets.Count == 0 ? null : new(match.Groups["verb"].Value.StartsWith("add", StringComparison.OrdinalIgnoreCase)
            ? LegacyQuestTaskOperationKind.AddDialog : LegacyQuestTaskOperationKind.DialogLink, sourceLine, line, targets.ToArray(), [], null);
    }

    // From DaggerfallQuestEnvironment.cs
    private static LegacyQuestTaskOperation? CompileEnvironment(string line, int sourceLine)
    {
        if (Regex.Match(line, @"^(climate|season|weather)\s+(base\s+)?([a-z0-9]+)$", RegexOptions.IgnoreCase) is { Success: true } condition)
        {
            var kind = Enum.Parse<LegacyQuestTaskOperationKind>(condition.Groups[1].Value, true);
            return new(kind, sourceLine, line, [(condition.Groups[2].Value + condition.Groups[3].Value).Trim().ToLowerInvariant()], [], null);
        }
        if (Regex.Match(line, @"^play\s+(song|video)\s+([a-zA-Z0-9_-]+)$", RegexOptions.IgnoreCase) is { Success: true } media)
            return new(media.Groups[1].Value.Equals("song", StringComparison.OrdinalIgnoreCase) ? LegacyQuestTaskOperationKind.PlaySong : LegacyQuestTaskOperationKind.PlayVideo,
                sourceLine, line, [media.Groups[2].Value], [], null);
        if (Regex.Match(line, @"^play\s+sound\s+(\w+)\s+(?:every\s+(\d+)\s+minutes\s+(\d+)\s+times|(\d+)\s+(\d+))$", RegexOptions.IgnoreCase) is { Success: true } sound)
            return new(LegacyQuestTaskOperationKind.PlaySound, sourceLine, line,
                [sound.Groups[1].Value, sound.Groups[2].Success ? sound.Groups[2].Value : sound.Groups[4].Value,
                    sound.Groups[3].Success ? sound.Groups[3].Value : "0"], [], null);
        return null;
    }

    // From DaggerfallQuestFoeRelations.cs
    private static readonly System.Text.RegularExpressions.Regex FoeRelation = Header(@"^(?:change\s+foe\s+(?<foe>[a-zA-Z0-9_.-]+)\s+(?:(?<team>team)\s+(?<value>\w+)|(?<infighting>infighting)\s+(?<value>true|false))|(?<restrain>restrain|unrestrain)\s+foe\s+(?<foe>[a-zA-Z0-9_.-]+)|enemies\s+(?<enemies>makehostile|clear))$");
    private static LegacyQuestTaskOperation? CompileFoeRelations(string line, int sourceLine)
    {
        if (FoeRelation.Match(line) is not { Success: true } match) return null;
        var kind = match.Groups["team"].Success ? LegacyQuestTaskOperationKind.FoeTeam
            : match.Groups["infighting"].Success ? LegacyQuestTaskOperationKind.FoeInfighting
            : match.Groups["restrain"].Success ? LegacyQuestTaskOperationKind.FoeRestraint : LegacyQuestTaskOperationKind.Enemies;
        int value = kind switch
        {
            LegacyQuestTaskOperationKind.FoeTeam => DaggerfallFoeTeams.Parse(match.Groups["value"].Value),
            LegacyQuestTaskOperationKind.FoeInfighting => bool.Parse(match.Groups["value"].Value) ? 1 : 0,
            LegacyQuestTaskOperationKind.FoeRestraint => match.Groups["restrain"].Value.Equals("restrain", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
            _ => match.Groups["enemies"].Value.Equals("clear", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
        };
        return new(kind, sourceLine, line, kind == LegacyQuestTaskOperationKind.Enemies ? [] : [Canonical(match.Groups["foe"].Value)], [], null, Step: value);
    }

    // From DaggerfallQuestItemInteractions.cs
    private static readonly Regex ClickedItem = Header(@"^clicked\s+item\s+(?<item>[a-zA-Z0-9_.-]+)(?:\s+say\s+(?<message>[a-zA-Z0-9_.-]+))?$");
    private static readonly Regex TotingItem = Header(@"^toting\s+(?<item>[a-zA-Z0-9_.-]+)\s+and\s+(?<npc>[a-zA-Z0-9_.-]+)\s+clicked(?:\s+saying\s+(?<message>[a-zA-Z0-9_.-]+))?$");
    private static readonly Regex ItemUsed = Header(@"^(?<item>[a-zA-Z0-9_.-]+)\s+used(?:\s+saying\s+(?<message>\d+))?\s+do\s+(?<task>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex GiveItem = Header(@"^give\s+item\s+(?<item>[a-zA-Z0-9_.-]+)\s+to\s+(?<target>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex PayMoney = Header(@"^pay\s+(?<amount>\d+)\s+(?<kind>money|gold)\s+do\s+(?<paid>[a-zA-Z0-9_.-]+)\s+otherwise\s+do\s+(?<unpaid>[a-zA-Z0-9_.-]+)$");
    private static LegacyQuestTaskOperation? CompileItemInteraction(string line, int sourceLine)
    {
        var match = ClickedItem.Match(line);
        var kind = LegacyQuestTaskOperationKind.ClickedItem;
        if (!match.Success) { match = TotingItem.Match(line); kind = LegacyQuestTaskOperationKind.TotingItem; }
        if (!match.Success) { match = ItemUsed.Match(line); kind = LegacyQuestTaskOperationKind.ItemUsed; }
        if (match.Success)
        {
            string text = match.Groups["message"].Value;
            int? message = int.TryParse(text, out int number) ? number : null;
            string[] targets = [Canonical(match.Groups["item"].Value)];
            if (match.Groups["npc"].Success) targets = [targets[0], Canonical(match.Groups["npc"].Value)];
            if (match.Groups["task"].Success) targets = [targets[0], Canonical(match.Groups["task"].Value)];
            return new(kind, sourceLine, line, targets, [], message, MessageAlias: message is null && text.Length > 0 ? text : null);
        }
        if (GiveItem.Match(line) is { Success: true } give)
            return new(LegacyQuestTaskOperationKind.GiveItem, sourceLine, line, [Canonical(give.Groups["item"].Value), Canonical(give.Groups["target"].Value)], [], null);
        if (PayMoney.Match(line) is { Success: true } pay)
            return new(LegacyQuestTaskOperationKind.PayMoney, sourceLine, line, [Canonical(pay.Groups["paid"].Value), Canonical(pay.Groups["unpaid"].Value), pay.Groups["kind"].Value], [], null,
                Step: Step(pay.Groups["amount"].Value, sourceLine));
        return null;
    }

    // From DaggerfallQuestMagic.cs
    private static LegacyQuestTaskOperation? CompileMagic(string line, int sourceLine)
    {
        if (Regex.Match(line, @"^cast\s+([a-zA-Z0-9'_.-]+)\s+(spell|effect)\s+do\s+([a-zA-Z0-9_.-]+)$", RegexOptions.IgnoreCase) is { Success: true } watch)
            return new(watch.Groups[2].Value.Equals("effect", StringComparison.OrdinalIgnoreCase) ? LegacyQuestTaskOperationKind.CastEffectDo : LegacyQuestTaskOperationKind.CastSpellDo,
                sourceLine, line, [watch.Groups[1].Value, Canonical(watch.Groups[3].Value)], [], null);
        if (Regex.Match(line, @"^cast\s+([a-zA-Z0-9'_.-]+)\s+(custom\s+)?spell\s+on\s+([a-zA-Z0-9_.-]+)$", RegexOptions.IgnoreCase) is { Success: true } foe)
            return new(LegacyQuestTaskOperationKind.CastSpellOnFoe, sourceLine, line,
                [foe.Groups[1].Value, Canonical(foe.Groups[3].Value), foe.Groups[2].Success ? "custom" : "classic"], [], null);
        return null;
    }

    // From DaggerfallQuestNpcLifecycle.cs
    private static readonly System.Text.RegularExpressions.Regex NpcLifecycle = Header(@"^(?<verb>create|hide|restore|destroy)\s+npc\s+(?<symbol>[a-zA-Z0-9_.-]+)$|^(?<verb>destroy|hide|restore)\s+(?<symbol>[a-zA-Z0-9_.-]+)$");
    private static readonly System.Text.RegularExpressions.Regex NpcAvailable = Header(@"^when\s+(?<person>[a-zA-Z0-9_.-]+)\s+is\s+available$");
    private static LegacyQuestTaskOperation? CompileNpcLifecycle(string line, int sourceLine)
    {
        if (NpcAvailable.Match(line) is { Success: true } available)
            return new(LegacyQuestTaskOperationKind.WhenNpcAvailable, sourceLine, line, [available.Groups["person"].Value], [], null);
        if (NpcLifecycle.Match(line) is not { Success: true } match) return null;
        var kind = match.Groups["verb"].Value.ToLowerInvariant() switch
        {
            "create" => LegacyQuestTaskOperationKind.CreateNpc,
            "hide" => LegacyQuestTaskOperationKind.HideNpc,
            "restore" => LegacyQuestTaskOperationKind.RestoreNpc,
            _ => LegacyQuestTaskOperationKind.DestroyNpc,
        };
        return new(kind, sourceLine, line, [Canonical(match.Groups["symbol"].Value)], [], null);
    }

    // From DaggerfallQuestRewards.cs
    private static readonly System.Text.RegularExpressions.Regex GivePc = Header(@"^give\s+pc\s+(?<item>[a-zA-Z0-9_.-]+)(?:\s+notify\s+(?<message>[a-zA-Z0-9_.-]+)|\s+(?<silent>silently))?$");
    private static LegacyQuestTaskOperation? CompileReward(string line, int sourceLine)
    {
        if (GivePc.Match(line) is not { Success: true } match) return null;
        string item = Canonical(match.Groups["item"].Value);
        string? message = match.Groups["message"].Success ? match.Groups["message"].Value : null;
        int? messageId = int.TryParse(message, out int number) ? number : null;
        int mode = match.Groups["silent"].Success ? 2 : message is not null && messageId != 0 ? 1 : 0;
        if (item == "nothing" && mode != 0) throw new ArgumentException("Give pc nothing does not accept notification modifiers.");
        return new(LegacyQuestTaskOperationKind.GivePc, sourceLine, line, [item], [], messageId,
            Step: mode, MessageAlias: messageId is null ? message : null);
    }

    // From DaggerfallQuestSocial.cs
    private static readonly Regex ChangeRepute = Header(@"^change\s+repute\s+with\s+(?<person>[a-zA-Z0-9_.-]+)\s+by\s+(?<amount>[+-]\d+)$");
    private static readonly Regex LegalRepute = Header(@"^legal\s+repute\s+(?<amount>[+-]?\d+)$");
    private static readonly Regex ReputeExceeds = Header(@"^repute\s+with\s+(?<person>[a-zA-Z0-9_.-]+)\s+exceeds\s+(?<amount>\d+)\s+do\s+(?<task>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex WhenRepute = Header(@"^when\s+repute\s+with\s+(?<person>[a-zA-Z0-9_.-]+)\s+is\s+at\s+least\s+(?<amount>\d+)$");
    private static readonly Regex SetCrime = Header(@"^setplayercrime\s+(?<crime>[a-zA-Z_]+)$");
    private static readonly Regex DeposeOffice = Header(@"^(?:depose|exile)\s+(?<person>[a-zA-Z0-9_.-]+)$");
    private static readonly Regex DeclareRegency = Header(@"^declare\s+regency\s+(?<person>[a-zA-Z0-9_.-]+)(?:\s+under\s+(?<regent>[a-zA-Z0-9_.-]+))?$");
    private static readonly Regex RestoreOffice = Header(@"^restore\s+office\s+(?<person>[a-zA-Z0-9_.-]+)$");
    private static LegacyQuestTaskOperation? CompileSocial(string line, int sourceLine)
    {
        foreach (var (pattern, kind) in new[] { (ChangeRepute, LegacyQuestTaskOperationKind.ChangeRepute),
            (LegalRepute, LegacyQuestTaskOperationKind.LegalRepute), (ReputeExceeds, LegacyQuestTaskOperationKind.ReputeExceeds),
            (WhenRepute, LegacyQuestTaskOperationKind.WhenRepute), (SetCrime, LegacyQuestTaskOperationKind.SetCrime),
            (DeposeOffice, LegacyQuestTaskOperationKind.DeposeOffice), (DeclareRegency, LegacyQuestTaskOperationKind.DeclareRegency),
            (RestoreOffice, LegacyQuestTaskOperationKind.RestoreOffice) })
        {
            var match = pattern.Match(line);
            if (!match.Success) continue;
            var targets = new List<string>();
            if (match.Groups["person"].Success) targets.Add(Canonical(match.Groups["person"].Value));
            if (match.Groups["regent"].Success) targets.Add(Canonical(match.Groups["regent"].Value));
            if (match.Groups["task"].Success) targets.Add(Canonical(match.Groups["task"].Value));
            if (match.Groups["crime"].Success) targets.Add(match.Groups["crime"].Value);
            return new(kind, sourceLine, line, targets.ToArray(), [], null,
                Step: match.Groups["amount"].Success ? int.Parse(match.Groups["amount"].Value, CultureInfo.InvariantCulture) : null);
        }
        return null;
    }

    // From DaggerfallQuestSpawning.cs
    private static readonly System.Text.RegularExpressions.Regex SpawnFoe = Header(@"^(?<verb>create\s+foe|send)\s+(?<foe>[a-zA-Z0-9_.-]+)\s+every\s+(?<minutes>\d+)\s+minutes(?:\s+(?:(?<count>\d+)\s+times|(?<forever>indefinitely)))?\s+with\s+(?<chance>\d+)%\s+success(?:\s+msg\s+(?<message>\d+))?$");
    private static LegacyQuestTaskOperation? CompileSpawning(string line, int sourceLine)
    {
        if (line.Equals("spawncityguards", StringComparison.OrdinalIgnoreCase) || line.Equals("spawncityguards immediate", StringComparison.OrdinalIgnoreCase))
            return new(LegacyQuestTaskOperationKind.SpawnCityGuards, sourceLine, line, [], [], null, Step: line.EndsWith(" immediate", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        if (SpawnFoe.Match(line) is not { Success: true } match) return null;
        bool send = match.Groups["verb"].Value.Equals("send", StringComparison.OrdinalIgnoreCase);
        if (!send && !match.Groups["count"].Success && !match.Groups["forever"].Success)
            throw new ArgumentException($"Create foe at line {sourceLine} requires a count or indefinitely.");
        int chance = Step(match.Groups["chance"].Value, sourceLine);
        if (chance > 100) throw new ArgumentException($"Quest spawn chance at line {sourceLine} exceeds 100 percent.");
        int? count = match.Groups["count"].Success ? Step(match.Groups["count"].Value, sourceLine) : null;
        if (send && count == 0) count = null; // Source send's omitted/zero count means indefinite.
        return new(LegacyQuestTaskOperationKind.CreateFoe, sourceLine, line, [Canonical(match.Groups["foe"].Value)], [],
            match.Groups["message"].Success ? Step(match.Groups["message"].Value, sourceLine) : null,
            FoeSpawn: new(checked(Step(match.Groups["minutes"].Value, sourceLine) * 60), count, chance, send));
    }

    // From DaggerfallQuestWorldActions.cs
    private static readonly Regex DroppedAt = Header(@"^dropped\s+(?<item>[a-zA-Z0-9_.-]+)\s+at\s+(?<place>[a-zA-Z0-9_.-]+)(?:\s+saying\s+(?<message>\d+))?$");
    private static readonly Regex RevealPlace = Header(@"^reveal\s+(?<place>[a-zA-Z0-9_.-]+)(?:\s+(?<map>readmap)|\s+in\s+province\s+(?<region>\d+)\s+at\s+(?<location>\d+))?$");
    private static readonly Regex TeleportPlace = Header(@"^(?:teleport\s+pc\s+to\s+(?<place>[a-zA-Z0-9_.-]+)|transfer\s+pc\s+inside\s+(?<place>[a-zA-Z0-9_.-]+)\s+marker\s+(?<marker>\d+))$");
    private static readonly Regex[] WorldUpdates =
    [
        Header(@"^worldupdate\s+(?<kind>location)\s+at\s+(?<location>\d+)\s+in\s+region\s+(?<region>\d+)\s+variant\s+(?<variant>[a-zA-Z0-9_.-]+)$"),
        Header(@"^worldupdate\s+(?<kind>locationnew)\s+named\s+(?<name>.+)\s+in\s+region\s+(?<region>\d+)\s+variant\s+(?<variant>[a-zA-Z0-9_.-]+)$"),
    ];
    private static LegacyQuestTaskOperation? CompileWorldAction(string line, int sourceLine)
    {
        if (DroppedAt.Match(line) is { Success: true } drop)
            return new(LegacyQuestTaskOperationKind.DroppedAt, sourceLine, line, [Canonical(drop.Groups["item"].Value), Canonical(drop.Groups["place"].Value)], [],
                drop.Groups["message"].Success ? Step(drop.Groups["message"].Value, sourceLine) : null);
        if (RevealPlace.Match(line) is { Success: true } reveal)
            return new(LegacyQuestTaskOperationKind.RevealPlace, sourceLine, line,
                reveal.Groups["region"].Success ? [Canonical(reveal.Groups["place"].Value), reveal.Groups["region"].Value, reveal.Groups["location"].Value]
                    : [Canonical(reveal.Groups["place"].Value)], [], null, Step: reveal.Groups["map"].Success ? 1 : 0);
        if (TeleportPlace.Match(line) is { Success: true } teleport)
            return new(LegacyQuestTaskOperationKind.TeleportPlace, sourceLine, line, [Canonical(teleport.Groups["place"].Value)], [], null,
                MarkerIndex: teleport.Groups["marker"].Success ? Step(teleport.Groups["marker"].Value, sourceLine) : null);
        foreach (var pattern in WorldUpdates)
        {
            var match = pattern.Match(line);
            if (!match.Success) continue;
            string kind = match.Groups["kind"].Value.ToLowerInvariant();
            int? Number(string name) => match.Groups[name].Success ? Step(match.Groups[name].Value, sourceLine) : null;
            string? Text(string name) => match.Groups[name].Success ? match.Groups[name].Value : null;
            return new(LegacyQuestTaskOperationKind.WorldUpdate, sourceLine, line, [], [], null,
                WorldUpdate: new(kind, Number("region"), Number("location"), Text("name"), match.Groups["variant"].Value));
        }
        return null;
    }

    // From DaggerfallQuestWorldTriggers.cs
    private static readonly System.Text.RegularExpressions.Regex PcAt = Header(@"^pc\s+at\s+(?<any>any\s+)?(?<place>[a-zA-Z0-9_.-]+)\s+(?:set|do)\s+(?<task>[a-zA-Z0-9_.-]+)(?:\s+saying\s+(?<message>\d+))?$");
    private static readonly System.Text.RegularExpressions.Regex PcTransition = Header(@"^when\s+pc\s+(?<verb>enters|exits)\s+(?<place>[a-zA-Z0-9_.-]+)$");
    private static LegacyQuestTaskOperation? CompileWorldTrigger(string line, int sourceLine)
    {
        if (PcAt.Match(line) is { Success: true } at)
            return new(at.Groups["any"].Success ? LegacyQuestTaskOperationKind.PcAtAny : LegacyQuestTaskOperationKind.PcAt, sourceLine, line,
                [Canonical(at.Groups["place"].Value), Canonical(at.Groups["task"].Value)], [], at.Groups["message"].Success ? Step(at.Groups["message"].Value, sourceLine) : null);
        if (PcTransition.Match(line) is { Success: true } transition)
            return new(transition.Groups["verb"].Value.Equals("enters", StringComparison.OrdinalIgnoreCase) ? LegacyQuestTaskOperationKind.WhenPcEnters : LegacyQuestTaskOperationKind.WhenPcExits,
                sourceLine, line, [Canonical(transition.Groups["place"].Value)], [], null);
        return null;
    }
}
