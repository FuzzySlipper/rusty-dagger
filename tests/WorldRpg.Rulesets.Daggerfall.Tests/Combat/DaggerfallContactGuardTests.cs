using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.Facts;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Facts;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;
using Xunit;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;
using Fixture = WorldRpg.Rulesets.Daggerfall.Tests.DaggerfallCombatDamagePolicyTests.DamagePolicyFixture;
using KeyedRandom = WorldRpg.Rulesets.Daggerfall.Tests.DaggerfallContactRulesTests.KeyedRandom;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// What the player's guard does with a blow (#12956): certain from the front, nothing from behind, blunt by half, cheaper
/// behind a shield, and arrows by a shield or a perfect guard alone. The player stands at the origin and looks along +X.
/// </summary>
public sealed class DaggerfallContactGuardTests
{
    private const long Player = DaggerfallActorIdentity.PlayerEntityId;
    private const double Step = 1d / 60d;
    private static DaggerfallGuardTuning Numbers => DaggerfallGuardTuning.Default;

    private static void Run(Fixture fixture, double seconds)
    {
        FactBuffer<IProductFact> facts = new();
        for (int step = 0; step < (int)Math.Round(seconds / Step); step++) fixture.Guard.Step(Step, canGuard: true, GuardHands.Free, 1, 1, facts);
    }

    private static DaggerfallGuardAnswer? Blow(Fixture fixture, double degrees = 0d, bool blunt = false, bool shot = false, bool weapon = true)
    {
        (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180d);
        return fixture.Guard.Meets(Vector3.Zero, Vector3.UnitX, new Vector3((float)cos, 0f, (float)sin), blunt ? DaggerfallHarmChannels.Blunt : DaggerfallHarmChannels.Edged, shot, weapon);
    }

    [Fact]
    public void The_tunings_guard_is_the_default_one()
    {
        Assert.Equal(DaggerfallGuardTuning.Default, DaggerfallTuning.Defaults.Contact.Guard);
        Assert.Null(Numbers.With("perfectSeconds", -1d, out string wrong));
        Assert.Contains("perfectSeconds", wrong, StringComparison.Ordinal);
        Assert.Equal(.3d, Numbers.With("perfectSeconds", .3d, out _)!.Perfect);
        Assert.Null(Numbers.With("chance", 1d, out _));
    }

    [Theory]
    [InlineData(0d, GuardMet.Stopped)]
    [InlineData(55d, GuardMet.Stopped)]
    [InlineData(-55d, GuardMet.Stopped)]
    [InlineData(65d, GuardMet.Aside)]
    [InlineData(-90d, GuardMet.Aside)]
    [InlineData(180d, GuardMet.Aside)]
    public void It_stops_what_comes_from_the_front_and_nothing_from_the_side_or_behind(double degrees, GuardMet met)
    {
        using Fixture fixture = new();
        Assert.Null(Blow(fixture, degrees));
        fixture.Guard.Observe([ActionEdge.Pressed]);
        Run(fixture, .08d);
        Assert.Null(Blow(fixture, degrees));
        Run(fixture, .4d);
        Assert.Equal(met, Blow(fixture, degrees)!.Value.Met);
    }

    [Fact]
    public void A_blunt_blow_comes_through_by_half_and_costs_what_any_other_does()
    {
        using Fixture fixture = new();
        fixture.Guard.Observe([ActionEdge.Pressed]);
        Run(fixture, Numbers.Grace + Numbers.Grows + .1d);
        double before = fixture.PlayerStamina;

        DaggerfallGuardAnswer answer = Blow(fixture, blunt: true)!.Value;

        Assert.Equal((GuardMet.Partly, .5d), (answer.Met, answer.Stops));
        Assert.Equal(Numbers.Blow, before - fixture.PlayerStamina, 3);
    }

    [Fact]
    public void A_shield_makes_holding_and_blows_cheaper()
    {
        double Costs(bool shield)
        {
            using Fixture fixture = new();
            if (shield) fixture.EquipPlayerShield("buckler", 5001);
            double full = fixture.PlayerStamina;
            fixture.Guard.Observe([ActionEdge.Pressed]);
            Run(fixture, 4d);
            Assert.Equal(shield, Blow(fixture)!.Value.Shield);
            return full - fixture.PlayerStamina;
        }

        Assert.Equal(Numbers.Shield, Costs(shield: true) / Costs(shield: false), 2);
    }

    [Fact]
    public void Two_blows_at_one_moment_can_get_two_answers_and_the_guard_that_broke_stays_down_until_there_is_breath()
    {
        using Fixture fixture = new();
        fixture.Guard.Observe([ActionEdge.Pressed]);
        Run(fixture, Numbers.Grace + Numbers.Grows + .1d);
        fixture.SetPlayerStamina(Numbers.Blow + 5d);

        Assert.Equal(GuardMet.Stopped, Blow(fixture)!.Value.Met);
        DaggerfallGuardAnswer second = Blow(fixture)!.Value;
        Assert.Equal((GuardMet.Broke, true), (second.Met, second.Broke));
        Assert.Equal(0d, fixture.PlayerStamina, 3);
        Assert.Null(Blow(fixture));

        fixture.SetPlayerStamina(Numbers.Again - 1d);
        Run(fixture, 1d);
        Assert.False(fixture.Guard.Raised);
        Assert.Equal(KeptDown.Breath, fixture.Guard.KeptDown);
        fixture.SetPlayerStamina(Numbers.Again);
        Run(fixture, .2d);
        Assert.True(fixture.Guard.Raised);
    }

    [Fact]
    public void Rest_makes_it_fresh_and_brings_it_down()
    {
        using Fixture fixture = new();
        fixture.Guard.Observe([ActionEdge.Pressed]);
        Run(fixture, 3d);
        Assert.Equal(1F, fixture.Guard.Read().Tired);

        fixture.Guard.Rest(3600d);

        Assert.Equal((GuardIs.Down, 0F), (fixture.Guard.Read().Does, fixture.Guard.Read().Tired));
        Run(fixture, .2d);
        Assert.False(fixture.Guard.Raised);
    }

    // Patch, 2026-12-27: a shield stops arrows on a plain guard, a weapon only as a perfect one, however hard that is to do.
    [Theory]
    [InlineData("shield", 2d, true, false)]
    [InlineData("weapon", 2d, false, false)]
    [InlineData("weapon", .05d, false, false)] // Not up yet.
    [InlineData("weapon", .12d, true, true)]
    [InlineData("weapon", .2d, true, true)]
    [InlineData("weapon", .3d, false, false)]
    [InlineData("nothing", .2d, false, false)]
    public void An_arrow_is_stopped_by_a_shield_held_up_or_a_weapon_raised_just_before_it_comes(string held, double before, bool stopped, bool perfect)
    {
        using Fixture fixture = new();
        if (held == "shield") fixture.EquipPlayerShield("buckler", 5001);
        double full = fixture.PlayerStamina;
        fixture.Guard.Observe([ActionEdge.Pressed]);
        Run(fixture, before);
        double spent = full - fixture.PlayerStamina;

        DaggerfallGuardAnswer? answer = Blow(fixture, shot: true, weapon: held == "weapon");

        Assert.Equal((stopped, perfect), (answer is { Stops: >= 1d }, answer is { Perfect: true }));
        // An arrow a weapon doesn't stop costs it nothing, nor does a perfect guard.
        if (held != "shield") Assert.Equal(spent, full - fixture.PlayerStamina, 6);
        // One from behind goes past any of them.
        Assert.False(Blow(fixture, 180d, shot: true) is { Stops: > 0d });
    }

    [Theory]
    [InlineData(.1d)]
    [InlineData(.2d)]
    [InlineData(.35d)]
    public void Tapping_again_and_again_makes_no_perfect_guard_after_the_first(double pause)
    {
        using Fixture fixture = new();
        int perfect = 0;
        for (int tap = 0; tap < 20; tap++)
        {
            fixture.Guard.Observe([ActionEdge.Pressed]);
            for (int step = 0; step < 18; step++)
            {
                Run(fixture, Step);
                if (tap > 0 && Blow(fixture, shot: true) is { Perfect: true }) perfect++;
            }
            fixture.Guard.Observe([ActionEdge.Released]);
            Run(fixture, pause);
        }
        Assert.Equal(0, perfect);
    }

    [Fact]
    public void A_perfect_guard_costs_nothing_in_close_fighting_even_when_it_is_tired()
    {
        using Fixture fixture = new();
        fixture.Guard.Observe([ActionEdge.Pressed]);
        Run(fixture, 3d);
        fixture.Guard.Observe([ActionEdge.Released]);
        Run(fixture, .75d);
        fixture.Guard.Observe([ActionEdge.Pressed]);
        Run(fixture, .15d);
        double before = fixture.PlayerStamina;
        Assert.True(fixture.Guard.Read().Tired > 0F);

        Assert.True(Blow(fixture)!.Value.Perfect);
        Assert.Equal(before, fixture.PlayerStamina);
        Run(fixture, .2d);
        Assert.False(Blow(fixture)!.Value.Perfect);
        Assert.True(fixture.PlayerStamina < before);
    }

    [Fact]
    public void A_blow_it_stops_does_no_harm_and_says_so_and_one_it_doesnt_says_how_it_got_past()
    {
        IReadOnlyList<IProductFact> Struck(bool guards, Vector3 at)
        {
            using Fixture fixture = new(random: KeyedRandom.Create(8).Service);
            fixture.EquipNpcWeapon(2, "iron-longsword", 9001);
            fixture.Actors.Get(2).ApplyPose(new(WorldPoint.From(at), 0f));
            fixture.Touches(Player);
            if (guards) fixture.Guard.Observe([ActionEdge.Pressed]);
            Run(fixture, 1d);
            AttackRequest swing = new(2, Player, 5, 9, .125d, Delayed: true);
            fixture.StartSwing(swing, out _);
            return [.. fixture.DeliverImpact(swing), .. fixture.AdvanceFlight(5, 9, steps: 5)];
        }

        IReadOnlyList<IProductFact> front = Struck(true, Vector3.UnitX), behind = Struck(true, -Vector3.UnitX), open = Struck(false, Vector3.UnitX);
        Assert.Equal(GuardMet.Stopped, Assert.Single(front.OfType<BlowMetGuardFact>()).Answer.Met);
        Assert.DoesNotContain(front, fact => fact is AttackHitFact or AttackNegatedFact);
        Assert.Equal(GuardMet.Aside, Assert.Single(behind.OfType<BlowMetGuardFact>()).Answer.Met);
        Assert.Empty(open.OfType<BlowMetGuardFact>());
        Assert.Equal(Assert.Single(open.OfType<AttackHitFact>()).CalculatedDamage, Assert.Single(behind.OfType<AttackHitFact>()).CalculatedDamage);
        // What it did comes first, and how it got past the guard after it.
        Assert.True(behind.ToList().FindIndex(fact => fact is AttackHitFact) < behind.ToList().FindIndex(fact => fact is BlowMetGuardFact));
    }

    [Fact]
    public void An_arrow_struck_out_of_the_air_flies_on_aside_and_harms_no_one()
    {
        using Fixture fixture = new(random: KeyedRandom.Create(8).Service);
        fixture.ArrowsMeet(Player);
        AttackRequest shot = new(2, Player, 5, 9, .125d, Delayed: true);
        Assert.True(fixture.Delivery.DeferImpact(new DeferredAttackImpact(shot, fixture.Arrow(shot))));
        fixture.Guard.Observe([ActionEdge.Pressed]);
        Run(fixture, .2d);
        FactBuffer<IProductFact> buffer = new();
        Dictionary<long, WorldPoint> positions = [];

        fixture.Delivery.AdvanceFlight(5, 9, Step, positions, buffer);

        // The player looks along +X, so +Z is to the right: it goes ahead, up and to the right, slowly enough to be seen, and tumbles.
        DaggerfallRangedFlightView struck = Assert.Single(fixture.Delivery.ReadFlights(5, 9));
        for (int step = 0; step < 15; step++) fixture.Delivery.AdvanceFlight(5, 10 + (ulong)step, Step, positions, buffer);
        DaggerfallRangedFlightView aside = Assert.Single(fixture.Delivery.ReadFlights(5, 24));
        Vector3 went = aside.Position.ToVector() - struck.Position.ToVector();
        Assert.True(went.X > .5f && went.Y > .3f && went.Z > .3f && went.X > went.Z, $"{went}");
        Assert.InRange(went.Length(), 1f, 3f);
        Assert.True(Vector3.Dot(struck.Direction, aside.Direction) < 0f, "a quarter of a second on it points the other way");
        for (int step = 0; step < 45; step++) fixture.Delivery.AdvanceFlight(5, 25 + (ulong)step, Step, positions, buffer);
        Assert.Empty(fixture.Delivery.ReadFlights(5, 70));
        List<IProductFact> facts = [];
        buffer.Deliver(facts.Add);
        BlowMetGuardFact met = Assert.IsType<BlowMetGuardFact>(Assert.Single(facts));
        Assert.True(met is { Shot: true, Answer: { Perfect: true, Stops: 1d, Shield: false } });
    }
}
