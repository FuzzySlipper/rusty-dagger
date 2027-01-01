using Rusty.Engine.Mechanics;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>How a faction reputation change follows the catalog's authored relationships.</summary>
internal enum DaggerfallFactionReputationChange
{
    Direct,
    Propagate,
}

/// <summary>
/// What earned a rise in standing, for the board's opposed seats (<see cref="DaggerfallBoardStandingRipple"/>): ordinary
/// help, a political quest, which the opposed seats resent in full, or a ripple of the board's quarrels itself, which
/// ripples no further.
/// </summary>
internal enum DaggerfallStandingGain
{
    Ordinary,
    Political,
    Rippled,
}

/// <summary>One guild membership under the donor's social-group exclusivity rule.</summary>
internal sealed record DaggerfallGuildMembership(int GuildGroup, int FactionId, int Rank, int LastRankChangeDay, int NotedByGuild);

/// <summary>One current guild affiliation as it appears on the character sheet.</summary>
internal sealed record DaggerfallSocialAffiliationView(string Faction, string GuildGroup, int Rank, int Reputation, int Recognition, int FactionId = 0);

/// <summary>The reusable reaction answer for a faction, NPC talk, a service, or a quest condition.</summary>
internal readonly record struct DaggerfallFactionReaction(int FactionId, int FactionReputation, int PersonalReputation, int ActorDisposition = 0, int VouchBonus = 0)
{
    internal int Value => checked(FactionReputation + PersonalReputation + ActorDisposition + VouchBonus);
}

/// <summary>The shared guild eligibility answer; service and quest policy supply their own thresholds.</summary>
internal readonly record struct DaggerfallGuildEligibility(bool IsGuild, bool IsMember, int Rank, int Reputation)
{
    internal bool Meets(int minimumRank, int minimumReputation) =>
        IsGuild && IsMember && Rank >= minimumRank && Reputation >= minimumReputation;
}

/// <summary>
/// Persistent player social standing over the admitted faction catalog.  It deliberately has no
/// dependency on materialized NPC entities: talk, services and quests ask by faction identity, and
/// an NPC only supplies that identity when one is currently present.  The donor's mutable faction
/// standing, player social-group standing, regional legal standing, and one membership per guild
/// group have distinct records rather than overloaded quest variables.
/// </summary>
internal sealed class DaggerfallSocialState : IDaggerfallReactionSources
{
    internal const int MinimumReputation = -100;
    internal const int MaximumReputation = 100;
    internal const int SocialGroupCount = 11;
    internal const int MinimumPersonalReputation = short.MinValue;
    internal const int MaximumPersonalReputation = short.MaxValue;
    internal const int MaximumGuildRank = 9;

    // Donor FactionFile/FactionIDs and GuildNpcServices identities used by PersistentFactionData.
    private const int DarkBrotherhoodFactionId = 108;
    private const int GenericTempleFactionId = 450;
    private const int GenericKnightlyOrderFactionId = 844;
    private const int GodFactionType = 1;
    private static readonly HashSet<int> QuestorFactionIds = [63, 851, 804, 807, 240, 846];
    internal const long NormalizeIntervalMinutes = 112L * 24L * 60L;

    private readonly DaggerfallFactionsSet _catalog;
    private readonly DaggerfallRegionLiege _liege;
    private readonly Dictionary<int, int> _factionReputations;
    private readonly Dictionary<int, int> _regionalReputations = [];
    private readonly Dictionary<int, int> _personalReputations = [];
    private readonly Dictionary<int, DaggerfallGuildMembership> _memberships = [];
    private int _biographyReactionModifier;
    // Live effects are reconstructed from their owners, never serialized as permanent standing.
    private readonly Stat[] _reactionModifiers = Enumerable.Range(0, SocialGroupCount).Select(_ => new Stat(0)).ToArray();
    // Live legal contributions are reconstructed from active effects, never serialized as
    // permanent regional standing.  A region owns its own Stat so replacement/expiry removes
    // exactly the blessing source that admitted it while crime and loans continue to mutate the
    // persistent regional value below.
    private readonly Dictionary<int, Stat> _regionalReputationModifiers = [];
    private Func<long, FactionComponent?>? _actorFactions;
    private Func<long, int>? _actorDisposition;
    private Func<long, int>? _actorVouchBonus;
    private Func<DaggerfallNpc, int>? _officeStanding;

    /// <summary>Raised when a guild rank changes via join/promotion/demotion: (factionId, newRank).</summary>
    internal event Action<int, int>? GuildRankChanged;

    /// <summary>Raised when a direct/notable faction reputation change occurs: (factionId, delta).</summary>
    internal event Action<int, int>? FactionStandingChanged;

    /// <summary>
    /// Raised once for each change of standing <see cref="ChangeFactionReputation"/> makes that raises it: the faction the
    /// change was made with, the amount, before it spreads through the faction tree, and what earned it (the board's
    /// opposed seats hear it).
    /// </summary>
    internal event Action<int, int, DaggerfallStandingGain>? StandingGained;

    internal void BindActorFactions(Func<long, FactionComponent?> lookup) =>
        _actorFactions = lookup ?? throw new ArgumentNullException(nameof(lookup));

    internal void BindActorDisposition(Func<long, int> lookup) =>
        _actorDisposition = lookup ?? throw new ArgumentNullException(nameof(lookup));

    internal void BindActorVouchBonus(Func<long, int> lookup) =>
        _actorVouchBonus = lookup ?? throw new ArgumentNullException(nameof(lookup));

    private Func<DaggerfallNpc, IReadOnlyList<DaggerfallReactionShiftCause>>? _officeStandingDetails;

    /// <summary>Binds how a person's office, answering to a board seat, receives the player (<see cref="DaggerfallOfficeAllegiance.ReactionShift"/>).</summary>
    internal void BindOfficeStanding(Func<DaggerfallNpc, int> lookup)
    {
        _officeStanding = lookup ?? throw new ArgumentNullException(nameof(lookup));
        _officeStandingDetails = null;
    }

    /// <summary>Binds detailed office-allegiance reaction shifts so price breakdowns report each office's exact contribution (#11158).</summary>
    internal void BindOfficeStanding(Func<DaggerfallNpc, IReadOnlyList<DaggerfallReactionShiftCause>> lookup)
    {
        _officeStandingDetails = lookup ?? throw new ArgumentNullException(nameof(lookup));
        _officeStanding = npc =>
        {
            int sum = 0;
            foreach (DaggerfallReactionShiftCause shift in lookup(npc))
                sum += shift.Delta;
            return sum;
        };
    }

    /// <summary>
    /// Standing over <paramref name="catalog"/>, rippling through the faction tree as <paramref name="liege"/> has it; without
    /// one, as the catalog has it, as in a game with no political board.
    /// </summary>
    internal DaggerfallSocialState(DaggerfallFactionsSet catalog, DaggerfallRegionLiege? liege = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _liege = liege ?? new DaggerfallRegionLiege(catalog, DaggerfallBoardSeatSet.Empty);
        _factionReputations = catalog.Factions.Values.ToDictionary(faction => faction.Id, faction => Clamp(faction.Reputation));
        TownTalk = new DaggerfallTownTalk();
    }

    /// <summary>Rusty Worlds Knowledge, Talk, Rumours, and Feelings backing town news, notice boards, and personal feelings (DEC-14).</summary>
    internal DaggerfallTownTalk TownTalk { get; }

    /// <summary>The shape of the faction tree standing ripples through: each province's liege on the board.</summary>
    internal DaggerfallRegionLiege Liege => _liege;

    internal int FactionReputation(int factionId) => _factionReputations[RequireFaction(factionId).Id];

    internal int RegionalReputation(int region)
    {
        RequireRegion(region);
        int permanent = _regionalReputations.GetValueOrDefault(region);
        int contribution = _regionalReputationModifiers.GetValueOrDefault(region)?.ValueInt ?? 0;
        return Clamp(checked(permanent + contribution));
    }

    /// <summary>
    /// The regional legal standings the player has, in region order: every region with a recorded or
    /// live legal value plus the regions the caller names (such as the current one), each with its
    /// current value. A region outside the admitted catalog is not one the sheet can name and is skipped.
    /// </summary>
    internal IReadOnlyList<(int Region, int Reputation)> ReadRegionalReputations(IEnumerable<int> include) =>
        [.. _regionalReputations.Keys.Concat(_regionalReputationModifiers.Keys).Concat(include)
            .Where(region => region is >= 0 and <= 61 && _catalog.Regions.ContainsKey(region))
            .Distinct().Order().Select(region => (region, RegionalReputation(region)))];

    /// <summary>The player record's standing with one donor social group, independent of any NPC instance.</summary>
    internal int PersonalReputation(int socialGroup)
    {
        RequireSocialGroup(socialGroup);
        return _personalReputations.GetValueOrDefault(socialGroup);
    }

    /// <summary>
    /// Computes the persistent donor talk baseline from faction, social-group standing, and BIOG.
    /// </summary>
    internal DaggerfallFactionReaction ReactionForFaction(int factionId)
    {
        DaggerfallFactionDefinition faction = RequireFaction(factionId);
        int personal = faction.SocialGroup is >= 0 and < SocialGroupCount
            ? checked(PersonalReputation(faction.SocialGroup) + ReactionModifier(faction.SocialGroup))
            : 0;
        return new(faction.Id, FactionReputation(faction.Id), checked(personal + _biographyReactionModifier));
    }

    /// <summary>Sets the selected BIOG reaction assignment reconstructed from the character save.</summary>
    internal void SetBiographyReactionModifier(int value) => _biographyReactionModifier = value;

    /// <summary>
    /// What a new character's background does to standing: the biography's reaction modifier and the reputations it
    /// grants, read from Character's background policy.
    /// </summary>
    internal void ApplyBackground(DaggerfallDefinitions definitions, DaggerfallCareerDefinition career, DaggerfallCharacterBackgroundSave background)
    {
        SetBiographyReactionModifier(background.Modifiers.Reaction);
        foreach ((int faction, int amount) in DaggerfallCharacterBackgroundPolicy.FactionReputations(definitions, career, background))
            ChangeFactionReputation(faction, amount, DaggerfallFactionReputationChange.Propagate);
        foreach ((int group, int amount) in DaggerfallCharacterBackgroundPolicy.SocialReputations(definitions, career, background))
            ChangePersonalReputation(group, amount);
    }

    internal int ReactionModifier(int socialGroup)
    {
        RequireSocialGroup(socialGroup);
        return _reactionModifiers[socialGroup].ValueInt;
    }

    int IDaggerfallReactionSources.GroupCount => SocialGroupCount;
    void IDaggerfallReactionSources.SetReactionSource(int socialGroup, MechanicsSourceIdentity identity, int amount) =>
        SetReactionSource(socialGroup, identity, amount);
    void IDaggerfallReactionSources.RemoveReactionSource(MechanicsSourceIdentity identity) => RemoveReactionSource(identity);

    internal void SetReactionSource(int socialGroup, MechanicsSourceIdentity identity, int amount)
    {
        RequireSocialGroup(socialGroup);
        Stat stat = _reactionModifiers[socialGroup];
        StatId id = StatId.Parse($"reaction.group.{socialGroup}");
        stat.SetSources(id, [.. stat.Sources.Where(source => source.Identity != identity),
            new StatSource(identity, SourceDefinitionId.Parse("daggerfall.social.reaction"), 0,
                [new StatContributionDefinition(id, StackingGroupId.Parse("daggerfall.social.reaction"),
                    MechanicsStackingPolicy.Sum, new StatContribution.Add(amount))])]);
    }

    internal void RemoveReactionSource(MechanicsSourceIdentity identity)
    {
        foreach (Stat stat in _reactionModifiers) stat.RemoveSource(identity);
    }

    /// <summary>
    /// Resolves the canonical catalog faction used for social reaction with <paramref name="npc"/>, preferring the live
    /// <see cref="FactionComponent"/> (<see cref="FactionComponent.PrimaryFactionId"/>, then
    /// <see cref="FactionComponent.RegionalPeopleFactionId"/>) before falling back to <see cref="DaggerfallNpcAppearance.FactionId"/>.
    /// </summary>
    internal int ResolveNpcReactionFactionId(DaggerfallNpc npc, FactionComponent? factions = null)
    {
        ArgumentNullException.ThrowIfNull(npc);
        FactionComponent? resolved = factions ?? _actorFactions?.Invoke(npc.DurableId);
        if (resolved?.PrimaryFactionId is int primary && _catalog.Factions.ContainsKey(primary))
            return primary;
        if (resolved?.RegionalPeopleFactionId is int regional && _catalog.Factions.ContainsKey(regional))
            return regional;
        if (_catalog.Factions.ContainsKey(npc.Appearance.FactionId))
            return npc.Appearance.FactionId;
        return resolved?.PrimaryFactionId ?? resolved?.RegionalPeopleFactionId ?? npc.Appearance.FactionId;
    }

    /// <summary>Computes the same reaction for an NPC whether or not it is currently active in the world, combining faction standing, personal seller disposition, and trusted vouch bonus.</summary>
    internal DaggerfallFactionReaction ReactionForNpc(DaggerfallNpc npc, FactionComponent? factions = null)
    {
        ArgumentNullException.ThrowIfNull(npc);
        int factionId = ResolveNpcReactionFactionId(npc, factions);
        // A person's own disposition, and how the seat their office answers to takes the player.
        int disposition = (_actorDisposition?.Invoke(npc.DurableId) ?? 0) + (_officeStanding?.Invoke(npc) ?? 0);
        int vouchBonus = _actorVouchBonus?.Invoke(npc.DurableId) ?? 0;
        // Classic sprite placements also carry faction ids absent from FACTION.TXT. Preserve that source
        // identity, give people without a catalog faction a neutral faction baseline, and still honor personal disposition and trusted vouches.
        return !_catalog.Factions.ContainsKey(factionId)
            ? new(factionId, 0, 0, disposition, vouchBonus)
            : ReactionForFaction(factionId) with { ActorDisposition = disposition, VouchBonus = vouchBonus };
    }

    /// <summary>Bounded trade reaction in [-100, 100] combining the seller's personal standing, faction standing, and office allegiance.</summary>
    internal int TradeReactionForNpc(DaggerfallNpc npc, FactionComponent? factions = null) =>
        DescribeTradeReactionForNpc(npc, factions).Total;

    /// <summary>
    /// Computes the bounded trade reaction for <paramref name="npc"/> together with the exact split between base
    /// social standing (faction + disposition + vouch) and board office allegiance shifts (#11158).
    /// </summary>
    internal DaggerfallTradeReactionBreakdown DescribeTradeReactionForNpc(DaggerfallNpc npc, FactionComponent? factions = null)
    {
        ArgumentNullException.ThrowIfNull(npc);
        int factionId = ResolveNpcReactionFactionId(npc, factions);
        int actorDisposition = _actorDisposition?.Invoke(npc.DurableId) ?? 0;
        IReadOnlyList<DaggerfallReactionShiftCause> officeShifts = _officeStandingDetails?.Invoke(npc)
            ?? (_officeStanding is not null && _officeStanding(npc) is int rawOffice && rawOffice != 0
                ? [new DaggerfallReactionShiftCause("Local office allegiance", rawOffice)]
                : []);
        int officeTotal = 0;
        foreach (DaggerfallReactionShiftCause shift in officeShifts)
            officeTotal += shift.Delta;
        int vouchBonus = _actorVouchBonus?.Invoke(npc.DurableId) ?? 0;
        DaggerfallFactionReaction baseReaction = !_catalog.Factions.ContainsKey(factionId)
            ? new(factionId, 0, 0, actorDisposition, vouchBonus)
            : ReactionForFaction(factionId) with { ActorDisposition = actorDisposition, VouchBonus = vouchBonus };
        int baseSocial = baseReaction.Value;
        int total = Math.Clamp(checked(baseSocial + officeTotal), MinimumReputation, MaximumReputation);
        return new(total, baseSocial, officeShifts);
    }

    /// <summary>Changes player standing with a social group and clamps it to the current social contract.</summary>
    internal int ChangePersonalReputation(int socialGroup, int amount)
    {
        RequireSocialGroup(socialGroup);
        // PlayerEntity stores these as signed shorts; unlike faction/legal reputation the donor
        // does not normalize or clamp them to the -100..100 standing range.
        int value = Math.Clamp(checked(PersonalReputation(socialGroup) + amount), MinimumPersonalReputation, MaximumPersonalReputation);
        _personalReputations[socialGroup] = value;
        return value;
    }

    /// <summary>Changes regional legal standing; the current social owner enforces the donor's bounds.</summary>
    internal int ChangeRegionalReputation(int region, int amount)
    {
        RequireRegion(region);
        // A temporary legal contribution must not become permanent merely because a crime or
        // loan settlement occurs while it is active.  Mutations therefore read the saved base.
        int value = Clamp(checked(_regionalReputations.GetValueOrDefault(region) + amount));
        _regionalReputations[region] = value;
        return value;
    }

    /// <summary>Installs one live legal contribution owned by an active effect.</summary>
    internal void SetRegionalReputationSource(int region, MechanicsSourceIdentity identity, int amount)
    {
        RequireRegion(region);
        ArgumentNullException.ThrowIfNull(identity);
        if (!_regionalReputationModifiers.TryGetValue(region, out Stat? stat))
        {
            stat = new Stat(0);
            _regionalReputationModifiers.Add(region, stat);
        }
        StatId id = StatId.Parse($"legal.region.{region}");
        stat.SetSources(id, [.. stat.Sources.Where(source => source.Identity != identity),
            new StatSource(identity, SourceDefinitionId.Parse("daggerfall.social.legal"), 0,
                [new StatContributionDefinition(id, StackingGroupId.Parse("daggerfall.social.legal"),
                    MechanicsStackingPolicy.Sum, new StatContribution.Add(amount))])]);
    }

    /// <summary>Removes one live legal contribution without touching saved regional standing.</summary>
    internal void RemoveRegionalReputationSource(int region, MechanicsSourceIdentity identity)
    {
        RequireRegion(region);
        ArgumentNullException.ThrowIfNull(identity);
        if (_regionalReputationModifiers.TryGetValue(region, out Stat? stat))
        {
            stat.RemoveSource(identity);
            if (stat.Sources.Count == 0) _regionalReputationModifiers.Remove(region);
        }
    }

    /// <summary>
    /// Changes faction standing directly or through the catalog's allies, enemies and hierarchy.
    /// Relationship changes happen first, then the hierarchy root, initiator and descendants receive
    /// the donor's full/half propagation values in deterministic catalog order.
    /// </summary>
    internal int ChangeFactionReputation(int factionId, int amount, DaggerfallFactionReputationChange change = DaggerfallFactionReputationChange.Direct,
        DaggerfallStandingGain gain = DaggerfallStandingGain.Ordinary)
    {
        int standing = ApplyReputationChange(factionId, amount, change);
        if (amount > 0) StandingGained?.Invoke(factionId, amount, gain);
        return standing;
    }

    private int ApplyReputationChange(int factionId, int amount, DaggerfallFactionReputationChange change)
    {
        DaggerfallFactionDefinition faction = RequireFaction(factionId);
        if (change == DaggerfallFactionReputationChange.Direct)
        {
            ApplyFactionChange(faction.Id, amount);
            return FactionReputation(faction.Id);
        }
        if (change != DaggerfallFactionReputationChange.Propagate)
            throw new ArgumentOutOfRangeException(nameof(change), change, "A faction reputation change names no supported propagation policy.");

        // PersistentFactionData.ChangeReputation visits ally[i], enemy[i] for each of its three
        // source slots. The normalized catalog preserves each relation list's filed order, so zip
        // those ordinal slots instead of grouping all allies before all enemies; clamped duplicate
        // links remain observably ordered.
        int linkSlots = Math.Max(faction.Allies.Count, faction.Enemies.Count);
        for (int slot = 0; slot < linkSlots; slot++)
        {
            if (slot < faction.Allies.Count && _catalog.Factions.ContainsKey(faction.Allies[slot]))
                ApplyFactionChange(faction.Allies[slot], amount / 2);
            if (slot < faction.Enemies.Count && _catalog.Factions.ContainsKey(faction.Enemies[slot]))
                ApplyFactionChange(faction.Enemies[slot], -(amount / 2));
        }

        // Classic makes knightly-order changes local, then adjusts Generic Knightly Order itself.
        // DFU deliberately extends this with generic child propagation; the compiled Daggerfall
        // ruleset targets classic behavior and therefore does not visit Smiths/Questers/etc. here.
        if (faction.GuildGroup == 9)
        {
            ApplyFactionChange(faction.Id, amount);
            if (_catalog.Factions.ContainsKey(GenericKnightlyOrderFactionId))
                ApplyFactionChange(GenericKnightlyOrderFactionId, amount);
            return FactionReputation(faction.Id);
        }

        // For all other groups, climb to the root except Dark Brotherhood, whose donor identity is
        // deliberately treated as a root despite having a parent.  A cycle cannot cause unbounded
        // propagation even when malformed catalog data reaches this current-state owner.
        DaggerfallFactionDefinition root = FindDonorPropagationRoot(faction);
        PropagateDonorHierarchy(root, faction.Id, amount, []);

        // A God root also changes the generic temple hierarchy.  This is a second donor propagation,
        // after the deity hierarchy, rather than a universal relationship inference.
        if (root.Type == GodFactionType && _catalog.Factions.ContainsKey(GenericTempleFactionId))
            ApplyReputationChange(GenericTempleFactionId, amount, DaggerfallFactionReputationChange.Propagate);
        return FactionReputation(faction.Id);
    }

    internal DaggerfallGuildEligibility GuildEligibility(int factionId)
    {
        DaggerfallFactionDefinition faction = RequireFaction(factionId);
        bool isGuild = faction.GuildGroup > 0;
        if (!isGuild || !_memberships.TryGetValue(faction.GuildGroup, out DaggerfallGuildMembership? membership) || membership.FactionId != faction.Id)
            return new(isGuild, false, -1, FactionReputation(faction.Id));
        return new(true, true, membership.Rank, FactionReputation(faction.Id));
    }

    /// <summary>
    /// Reads the player's current guild affiliations without taking a persistence snapshot.  The
    /// sheet needs membership standing, while saves remain an explicit boundary owned by Capture.
    /// </summary>
    internal IReadOnlyList<DaggerfallSocialAffiliationView> ReadAffiliations() =>
        _memberships.Values.OrderBy(membership => membership.GuildGroup).Select(membership =>
        {
            DaggerfallFactionDefinition faction = RequireFaction(membership.FactionId);
            return new DaggerfallSocialAffiliationView(faction.Name, faction.GuildGroupName, membership.Rank,
                FactionReputation(faction.Id), membership.NotedByGuild, faction.Id);
        }).ToArray();

    /// <summary>Joins the faction's guild group at rank zero; a different variant must be left first.</summary>
    internal DaggerfallGuildMembership JoinGuild(int factionId, int currentDay)
    {
        DaggerfallFactionDefinition faction = RequireGuild(factionId);
        if (_memberships.TryGetValue(faction.GuildGroup, out DaggerfallGuildMembership? existing))
        {
            if (existing.FactionId != faction.Id)
                throw new InvalidOperationException($"Guild group {faction.GuildGroup} already has membership in faction {existing.FactionId}.");
            return existing;
        }

        DaggerfallGuildMembership membership = new(faction.GuildGroup, faction.Id, 0, currentDay, 0);
        _memberships.Add(faction.GuildGroup, membership);
        GuildRankChanged?.Invoke(faction.Id, 0);
        return membership;
    }

    internal DaggerfallGuildMembership PromoteGuild(int factionId, int currentDay)
    {
        DaggerfallGuildMembership updated = ChangeGuildRank(factionId, 1, currentDay);
        GuildRankChanged?.Invoke(factionId, updated.Rank);
        return updated;
    }
    internal DaggerfallGuildMembership DemoteGuild(int factionId, int currentDay)
    {
        DaggerfallGuildMembership updated = ChangeGuildRank(factionId, -1, currentDay);
        GuildRankChanged?.Invoke(factionId, updated.Rank);
        return updated;
    }

    /// <summary>Records work the current guild notices; the donor field is byte-bounded.</summary>
    internal DaggerfallGuildMembership ChangeGuildRecognition(int factionId, int amount)
    {
        DaggerfallGuildMembership membership = RequireMembership(factionId);
        DaggerfallGuildMembership changed = membership with { NotedByGuild = Math.Clamp(checked(membership.NotedByGuild + amount), 0, byte.MaxValue) };
        _memberships[membership.GuildGroup] = changed;
        return changed;
    }

    /// <summary>Expulsion removes membership as the donor GuildManager does; no hidden parallel flag remains.</summary>
    internal bool ExpelGuild(int factionId)
    {
        DaggerfallGuildMembership membership = RequireMembership(factionId);
        return _memberships.Remove(membership.GuildGroup);
    }

    /// <summary>Moves only the donor's faction and regional standing one point toward zero at each 112-day boundary.</summary>
    internal void AdvanceElapsedMinutes(long minuteBefore, long minuteAfter)
    {
        if (minuteAfter < minuteBefore) throw new ArgumentOutOfRangeException(nameof(minuteAfter));
        // DaggerfallCalendar deliberately admits dates before its nominal start, whose DayNumber
        // and minute index are negative. Division must floor around zero so crossing any exact
        // 112-day boundary, including -interval and zero, normalizes exactly once.
        long first = FloorInterval(minuteBefore);
        long last = FloorInterval(minuteAfter);
        for (long interval = first; interval < last; interval++) NormalizeReputations();
    }

    internal DaggerfallSocialSave Capture() => new(
        [.. _factionReputations.OrderBy(entry => entry.Key).Select(entry => new DaggerfallFactionReputationSave(entry.Key, entry.Value))],
        [.. _regionalReputations.OrderBy(entry => entry.Key).Select(entry => new DaggerfallRegionalReputationSave(entry.Key, entry.Value))],
        [.. _personalReputations.OrderBy(entry => entry.Key).Select(entry => new DaggerfallPersonalReputationSave(entry.Key, entry.Value))],
        [.. _memberships.Values.OrderBy(entry => entry.GuildGroup).Select(entry => new DaggerfallGuildMembershipSave(entry.GuildGroup, entry.FactionId, entry.Rank, entry.LastRankChangeDay, entry.NotedByGuild))]);

    internal void Restore(DaggerfallSocialSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        saved.Validate(_catalog);
        // Validate() requires the complete current catalog set, so no missing entry can silently
        // fall back to an authored default during a development-schema restore.
        _factionReputations.Clear();
        foreach (DaggerfallFactionReputationSave entry in saved.Factions)
            _factionReputations.Add(entry.FactionId, entry.Value);
        _regionalReputations.Clear();
        foreach (DaggerfallRegionalReputationSave entry in saved.Regions)
            _regionalReputations.Add(entry.Region, entry.Value);
        _personalReputations.Clear();
        foreach (DaggerfallPersonalReputationSave entry in saved.Personal)
            _personalReputations.Add(entry.SocialGroup, entry.Value);
        _memberships.Clear();
        foreach (DaggerfallGuildMembershipSave entry in saved.Memberships)
            _memberships.Add(entry.GuildGroup, new(entry.GuildGroup, entry.FactionId, entry.Rank, entry.LastRankChangeDay, entry.NotedByGuild));
    }

    private void NormalizeReputations()
    {
        foreach (int factionId in _factionReputations.Keys.ToArray())
            _factionReputations[factionId] = MoveTowardZero(_factionReputations[factionId]);
        foreach (int region in _regionalReputations.Keys.ToArray())
            _regionalReputations[region] = MoveTowardZero(_regionalReputations[region]);
    }

    private DaggerfallGuildMembership ChangeGuildRank(int factionId, int delta, int currentDay)
    {
        DaggerfallGuildMembership membership = RequireMembership(factionId);
        int rank = Math.Clamp(checked(membership.Rank + delta), 0, MaximumGuildRank);
        DaggerfallGuildMembership changed = membership with { Rank = rank, LastRankChangeDay = rank == membership.Rank ? membership.LastRankChangeDay : currentDay };
        _memberships[membership.GuildGroup] = changed;
        return changed;
    }

    private void ApplyFactionChange(int factionId, int amount)
    {
        int before = _factionReputations[factionId];
        int after = Clamp(checked(before + amount));
        int actualDelta = after - before;
        if (actualDelta == 0)
            return;
        _factionReputations[factionId] = after;
        FactionStandingChanged?.Invoke(factionId, actualDelta);
    }

    private DaggerfallFactionDefinition FindDonorPropagationRoot(DaggerfallFactionDefinition faction)
    {
        // A province climbs to its liege on the board, so standing with a crown reaches its vassals' courts and people.
        HashSet<int> seen = [faction.Id];
        while (faction.Id != DarkBrotherhoodFactionId && _liege.ParentOf(faction) is not 0 and var parentId
            && _catalog.Factions.TryGetValue(parentId, out DaggerfallFactionDefinition? parent) && seen.Add(parent.Id))
        {
            faction = parent;
        }
        return faction;
    }

    private void PropagateDonorHierarchy(DaggerfallFactionDefinition faction, int initiator, int amount, HashSet<int> visited)
    {
        if (!visited.Add(faction.Id)) return;
        // PersistentFactionData.PropagateReputationChange gives full standing to the initiator,
        // a parentless root, and the six guild questor service identities; all other descendants
        // receive half.  Preserve authored child order to retain donor propagation order.
        int applied = faction.Id == initiator || _liege.ParentOf(faction) == 0 || QuestorFactionIds.Contains(faction.Id)
            ? amount
            : amount / 2;
        ApplyFactionChange(faction.Id, applied);
        foreach (int child in _liege.ChildrenOf(faction))
            if (_catalog.Factions.TryGetValue(child, out DaggerfallFactionDefinition? definition)) PropagateDonorHierarchy(definition, initiator, amount, visited);
    }

    private DaggerfallFactionDefinition RequireFaction(int factionId) =>
        _catalog.Factions.TryGetValue(factionId, out DaggerfallFactionDefinition? faction)
            ? faction
            : throw new ArgumentOutOfRangeException(nameof(factionId), factionId, "No admitted faction carries this identity.");

    private DaggerfallFactionDefinition RequireGuild(int factionId)
    {
        DaggerfallFactionDefinition faction = RequireFaction(factionId);
        if (faction.GuildGroup <= 0)
            throw new InvalidOperationException($"Faction {factionId} has no guild group.");
        return faction;
    }

    private DaggerfallGuildMembership RequireMembership(int factionId)
    {
        DaggerfallFactionDefinition faction = RequireGuild(factionId);
        if (!_memberships.TryGetValue(faction.GuildGroup, out DaggerfallGuildMembership? membership) || membership.FactionId != faction.Id)
            throw new InvalidOperationException($"The player is not a member of faction {factionId}.");
        return membership;
    }

    private void RequireRegion(int region)
    {
        if (region is < 0 or > 61 || !_catalog.Regions.ContainsKey(region))
            throw new ArgumentOutOfRangeException(nameof(region), region, "No admitted classic region carries this identity.");
    }

    private static void RequireSocialGroup(int socialGroup)
    {
        if (socialGroup is < 0 or >= SocialGroupCount)
            throw new ArgumentOutOfRangeException(nameof(socialGroup), socialGroup, "No donor social group carries this identity.");
    }

    private static long FloorInterval(long minute)
    {
        long quotient = Math.DivRem(minute, NormalizeIntervalMinutes, out long remainder);
        return remainder < 0 ? quotient - 1 : quotient;
    }

    private static int Clamp(int value) => Math.Clamp(value, MinimumReputation, MaximumReputation);
    private static int MoveTowardZero(int value) => value < 0 ? value + 1 : value > 0 ? value - 1 : 0;
}
