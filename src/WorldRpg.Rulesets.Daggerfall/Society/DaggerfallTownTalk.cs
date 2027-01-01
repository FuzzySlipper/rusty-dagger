using RustyWorlds.Actors;
using RustyWorlds.Minding;
using RustyWorlds.Noticing;
using RustyWorlds.Telling;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Town talk, rumours, notice-board knowledge, and personal feelings backed by Rusty Worlds
/// <see cref="Knowledge"/>, <see cref="Talk"/>, <see cref="Rumours"/>, and <see cref="Feelings"/> (DEC-14).
/// Bridges Daggerfall's overland word-spread wavefronts, office proclamations, notice boards, and NPC
/// conversations onto Worlds' canonical knowledge/rumour/feeling model without duplicating persistence.
/// </summary>
internal sealed class DaggerfallTownTalk
{
    internal const string PlayerHolder = "player";
    private const double DefaultRumourHalfMinutes = 120d;
    private const double DefaultRumourLastsMinutes = 14d * 24d * 60d;

    private readonly Knowledge _knowledge;
    private readonly Talk _talk;
    private readonly Rumours _rumours;
    private readonly Feelings _feelings;
    private readonly HashSet<string> _publishedMatters = new(StringComparer.Ordinal);

    internal DaggerfallTownTalk()
    {
        _knowledge = new Knowledge(new KnowingRules());
        _feelings = new Feelings(new FeelingRules(), _knowledge, (_, _, _, _) => { });
        _rumours = new Rumours(new RumourRules(), _knowledge, OnHeard);
        _talk = new Talk(new TalkRules(), _knowledge, OnHeard);
    }

    internal Knowledge Knowledge => _knowledge;
    internal Talk Talk => _talk;
    internal Rumours Rumours => _rumours;
    internal Feelings Feelings => _feelings;

    internal static string TownKey(DaggerfallSiteId site) => $"town:{site.Region}:{site.Index}";
    internal static string BoardKey(DaggerfallSiteId site) => $"board:{site.Region}:{site.Index}";
    internal static string PersonKey(long durableId) => $"npc:{durableId}";

    /// <summary>
    /// Publishes an arrived news item or office proclamation into <paramref name="site"/>'s Worlds
    /// <see cref="Knowledge"/>, posts it onto the town's notice board via <see cref="Talk.Tell"/>, and starts
    /// a <see cref="Rumours.Learns"/> wave so townspeople who step out hear it through Worlds.
    /// Idempotent per <c>(site, eventId)</c>.
    /// </summary>
    internal void PublishTownNews(DaggerfallSiteId site, string eventId, string summary, double atMinutes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        string town = TownKey(site);
        string key = $"{town}|{eventId}";
        if (!_publishedMatters.Add(key)) return;

        Learned learned = _knowledge.Learns(town, new Account(eventId, summary) { At = atMinutes }, How.Heard, atMinutes);
        _rumours.Learns(town, learned, atMinutes);
        _talk.Tell(town, BoardKey(site), atMinutes, matter: eventId);
    }

    /// <summary>Records that the player read <paramref name="site"/>'s notice board via <see cref="Talk.Reads"/>.</summary>
    internal IReadOnlyList<Learned> PlayerReadsBoard(DaggerfallSiteId site, double atMinutes) =>
        _talk.Reads(PlayerHolder, BoardKey(site), atMinutes);

    /// <summary>
    /// Brings <paramref name="actorId"/> out of <paramref name="site"/>'s rumour pool via <see cref="Rumours.ComesOut"/>
    /// and transfers what they know to the player via <see cref="Talk.Tell"/>.
    /// </summary>
    internal Told PersonSpeaksToPlayer(long actorId, DaggerfallSiteId site, double atMinutes, string? matter = null)
    {
        string who = PersonKey(actorId);
        _rumours.ComesOut(who, TownKey(site), atMinutes);
        return _talk.Tell(who, PlayerHolder, atMinutes, matter);
    }

    /// <summary>Returns all non-expired rumours currently circulating in <paramref name="site"/> via <see cref="Rumours.Of"/>.</summary>
    internal IReadOnlyList<Rumour> ActiveRumoursAt(DaggerfallSiteId site, double atMinutes) =>
        [.. _rumours.Of(TownKey(site), atMinutes)];

    /// <summary>Records a personal feeling cause from <paramref name="actorId"/> toward the player through Worlds <see cref="Feelings"/>.</summary>
    internal void RecordPersonalFeeling(long actorId, string matter, string what, double liking, double fear, double atMinutes, double? fadesMinutes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(matter);
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        string who = PersonKey(actorId);
        _feelings.Feels(who, matter, new Felt(PlayerHolder, what, liking, fear, fadesMinutes), atMinutes);
    }

    /// <summary>Reads <paramref name="actorId"/>'s current Worlds <see cref="Feeling"/> toward the player.</summary>
    internal Feeling FeelingTowardPlayer(long actorId, double atMinutes) =>
        _feelings.Of(PersonKey(actorId), PlayerHolder, atMinutes);

    /// <summary>Reads the reasons <paramref name="actorId"/> feels as they do toward the player via <see cref="Feelings.Why"/>.</summary>
    internal IReadOnlyList<Cause> FeelingReasons(long actorId, double atMinutes) =>
        _feelings.Why(PersonKey(actorId), PlayerHolder, atMinutes);

    private void OnHeard(string who, Learned learned, double at)
    {
        if (who.StartsWith("npc:", StringComparison.Ordinal))
            _feelings.Learns(who, learned.Account.Matter, at);
    }

    private sealed class KnowingRules : IKnowingRules
    {
        public string Name(string who) => who;
        public string Say(Account account) => account.What;
        public double Lasts(string holder, Learned learned) => DefaultRumourLastsMinutes;
    }

    private sealed class TalkRules : ITalkRules
    {
        public (double Least, double Most) Until(string teller, string company) => (2d, 10d);
        public Saying Says(string teller, string to, Learned known, double at) => known.Account;
    }

    private sealed class RumourRules : IRumourRules
    {
        public Spread Spreads(string place, Learned learned) => new(DefaultRumourHalfMinutes, 0.95d, DefaultRumourLastsMinutes);
        public IEnumerable<string> Concerns(string place, Learned learned) => [];
    }

    private sealed class FeelingRules : IFeelingRules
    {
        public Felt? Feels(string who, Learned learned, Feelings feelings, double at) => null;
        public Limits Limits(string who, string toward) => new(-25d, 25d);
    }
}
